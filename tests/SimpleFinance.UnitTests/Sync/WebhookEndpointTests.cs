using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Infrastructure.Persistence;

namespace SimpleFinance.UnitTests.Sync;

/// <summary>
/// SYNC-01: POST /api/webhooks/pluggy is a durable-queue receiver -- auth-gated (constant-time
/// secret header compare, no JWT), dedup-by-eventId, and does zero synchronous reconciliation
/// work (verified by asserting the fake IBackgroundJobClient.Create was invoked, never by
/// wall-clock timing). Mirrors AuthApiFactory's WebApplicationFactory-against-InMemory pattern
/// from Phase 1 (01-04-SUMMARY.md), with a fake IBackgroundJobClient swapped in so no real
/// Hangfire server/Postgres storage is needed for these tests (Program.cs already skips
/// AddHangfire/AddHangfireServer entirely under the "Testing" environment).
/// </summary>
public class WebhookEndpointTests
{
    private const string WebhookPath = "/api/webhooks/pluggy";

    [Fact]
    public async Task MissingSecretHeader_Returns401_AndPersistsNoWebhookEvent()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookPath)
        {
            Content = JsonBody(new { eventId = "evt-no-header", @event = "item/updated", itemId = "item-1" }),
        };

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await GetWebhookEventsAsync(factory));
        Assert.Empty(factory.BackgroundJobClient.CreatedJobs);
    }

    [Fact]
    public async Task WrongSecretHeader_Returns401_AndPersistsNoWebhookEvent()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookPath)
        {
            Content = JsonBody(new { eventId = "evt-wrong-header", @event = "item/updated", itemId = "item-1" }),
        };
        request.Headers.Add(WebhookApiFactory.SecretHeaderName, "not-the-configured-secret");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await GetWebhookEventsAsync(factory));
        Assert.Empty(factory.BackgroundJobClient.CreatedJobs);
    }

    [Fact]
    public async Task ValidFreshEvent_PersistsExactlyOneRow_EnqueuesJob_ReturnsOk_NoSyncReconciliationSynchronously()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();

        var response = await SendValidWebhookAsync(client, "evt-fresh-1", "item/updated", "item-1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var events = await GetWebhookEventsAsync(factory);
        var persisted = Assert.Single(events);
        Assert.Equal("evt-fresh-1", persisted.EventId);
        Assert.Equal("item/updated", persisted.EventType);
        Assert.Equal("item-1", persisted.PluggyItemId);
        Assert.Equal(SimpleFinance.Domain.Enums.WebhookEventStatus.Pending, persisted.Status);

        // No synchronous reconciliation: the only downstream effect of a valid POST is a
        // background job being enqueued -- the endpoint itself never resolves
        // IFinancialDataProvider/ISyncReconciler.
        var enqueued = Assert.Single(factory.BackgroundJobClient.CreatedJobs);
        Assert.Contains("ProcessAsync", enqueued.Method.Name);
    }

    [Fact]
    public async Task ReplayedEventId_ReturnsOk_NoSecondRow_NoSecondEnqueue()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();

        var first = await SendValidWebhookAsync(client, "evt-replay-1", "item/updated", "item-1");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await SendValidWebhookAsync(client, "evt-replay-1", "item/updated", "item-1");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var events = await GetWebhookEventsAsync(factory);
        Assert.Single(events);
        Assert.Single(factory.BackgroundJobClient.CreatedJobs);
    }

    [Fact]
    public async Task JobCreationFailure_ReleasesEventForRetry()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();
        factory.BackgroundJobClient.FailNextCreate = true;

        // Once the queue rejects a job, retrying the same provider event must be able to enqueue it.
        using var first = await SendValidWebhookAsync(client, "evt-failed-enqueue", "item/updated", "item-1");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Empty(await GetWebhookEventsAsync(factory));

        using var retry = await SendValidWebhookAsync(client, "evt-failed-enqueue", "item/updated", "item-1");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Single(await GetWebhookEventsAsync(factory));
        Assert.Single(factory.BackgroundJobClient.CreatedJobs);
    }

    [Fact]
    public async Task MalformedPayload_MissingEventId_ReturnsBadRequest()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookPath)
        {
            Content = JsonBody(new { @event = "item/updated" }),
        };
        request.Headers.Add(WebhookApiFactory.SecretHeaderName, WebhookApiFactory.SecretHeaderValue);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await GetWebhookEventsAsync(factory));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"eventId\":\"invalid\\u0000id\"}")]
    [InlineData("{\"eventId\":\"invalid\\uD800id\"}")]
    public async Task MalformedPayload_IsRejectedWithoutPersistingOrEnqueuing(string body)
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookPath)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(WebhookApiFactory.SecretHeaderName, WebhookApiFactory.SecretHeaderValue);

        // Only an object with a Unicode identifier representable in PostgreSQL text is valid.
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await GetWebhookEventsAsync(factory));
        Assert.Empty(factory.BackgroundJobClient.CreatedJobs);
    }

    [Fact]
    public async Task EventIdentifierExceedingDatabaseColumn_IsRejectedBeforePersistence()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();

        // WebhookEvents.EventId is a varchar(64). An oversized ID cannot be enqueued safely.
        using var response = await SendValidWebhookAsync(client, new string('a', 65), "item/updated", "item-1");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await GetWebhookEventsAsync(factory));
        Assert.Empty(factory.BackgroundJobClient.CreatedJobs);
    }

    [Fact]
    public async Task InvalidUtf8_IsRejectedInsteadOfReplacingBytesInAnIdentifier()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();
        // RFC 8259 section 8.1 requires UTF-8. A lead byte 0xC3 followed by 0x28 is invalid.
        // https://www.rfc-editor.org/rfc/rfc8259#section-8.1
        byte[] body = [.. "{\"eventId\":\""u8, 0xC3, 0x28, .. "\"}"u8];
        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookPath) { Content = new ByteArrayContent(body) };
        request.Headers.Add(WebhookApiFactory.SecretHeaderName, WebhookApiFactory.SecretHeaderValue);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await GetWebhookEventsAsync(factory));
    }

    [Fact]
    public async Task PayloadBeyondReverseProxyLimit_IsRejectedBeforeParsing()
    {
        using var factory = new WebhookApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookPath)
        {
            // frontend/nginx.conf enforces a 10 MiB body limit, also enforced at the API boundary.
            Content = new ByteArrayContent(new byte[10 * 1024 * 1024 + 1]),
        };
        request.Headers.Add(WebhookApiFactory.SecretHeaderName, WebhookApiFactory.SecretHeaderValue);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(await GetWebhookEventsAsync(factory));
    }

    [Fact]
    public async Task ConcurrentDuplicateInsert_IsAcknowledgedWithoutEnqueuingAgain()
    {
        using var factory = new WebhookApiFactory(new ConcurrentDuplicateInsert());
        using var client = factory.CreateClient();
        using var response = await SendValidWebhookAsync(client, "evt-contended", "item/updated", "item-1");

        // A unique-index conflict on EventId means the other delivery owns the enqueue.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(factory.BackgroundJobClient.CreatedJobs);
    }

    private sealed class ConcurrentDuplicateInsert : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            throw new DbUpdateException("Synthetic duplicate webhook insert", new PostgresException(
                "duplicate event", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: "IX_WebhookEvents_EventId"));
    }

    private static async Task<HttpResponseMessage> SendValidWebhookAsync(HttpClient client, string eventId, string eventType, string itemId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookPath)
        {
            Content = JsonBody(new { eventId, @event = eventType, itemId }),
        };
        request.Headers.Add(WebhookApiFactory.SecretHeaderName, WebhookApiFactory.SecretHeaderValue);
        return await client.SendAsync(request);
    }

    private static StringContent JsonBody(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private static async Task<List<WebhookEvent>> GetWebhookEventsAsync(WebhookApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        return await db.WebhookEvents.ToListAsync();
    }
}

/// <summary>
/// Boots the real SimpleFinance.Api host against an isolated EF Core InMemory database, following
/// AuthApiFactory's exact pattern (01-04-SUMMARY.md). Program.cs skips AddHangfire/
/// AddHangfireServer entirely under "Testing" (Hangfire.PostgreSql doesn't work against InMemory),
/// so this factory registers a fake <see cref="IBackgroundJobClient"/> in its place -- the
/// endpoint under test resolves IBackgroundJobClient from DI either way.
/// </summary>
internal sealed class WebhookApiFactory(SaveChangesInterceptor? interceptor = null) : WebApplicationFactory<Program>
{
    internal const string SecretHeaderName = "X-Webhook-Secret";
    internal const string SecretHeaderValue = "integration-test-webhook-secret";

    private readonly string _databaseName = Guid.NewGuid().ToString("N");

    public FakeBackgroundJobClient BackgroundJobClient { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SigningKey"] = "integration-test-signing-key-at-least-32-bytes-long-for-hmac256",
                ["Jwt:AccessTokenMinutes"] = "15",
                ["Jwt:RefreshTokenDays"] = "30",
                ["Cors:AllowedOrigin"] = "http://localhost:5173",
                ["Totp:EncryptionKey"] = TestSecrets.TotpEncryptionKey,
                ["Pluggy:ClientId"] = "test-client-id",
                ["Pluggy:ClientSecret"] = "test-client-secret",
                ["Pluggy:WebhookSecretHeaderName"] = SecretHeaderName,
                ["Pluggy:WebhookSecretValue"] = SecretHeaderValue,
            });
        });

        builder.ConfigureServices(services =>
        {
            // EF Core 10 composes DbContextOptions<T> from every IDbContextOptionsConfiguration<T>
            // registered in the container -- remove every SimpleFinanceDbContext-related
            // descriptor before re-registering it against InMemory (same fix AuthApiFactory
            // documents from 01-04).
            var descriptorsToRemove = services
                .Where(d =>
                    d.ServiceType == typeof(SimpleFinanceDbContext)
                    || d.ServiceType == typeof(DbContextOptions<SimpleFinanceDbContext>)
                    || (d.ServiceType.IsGenericType
                        && d.ServiceType.GetGenericArguments().Contains(typeof(SimpleFinanceDbContext))))
                .ToList();

            foreach (var descriptor in descriptorsToRemove)
            {
                services.Remove(descriptor);
            }

            services.AddDbContext<SimpleFinanceDbContext>(options =>
            {
                options.UseInMemoryDatabase(_databaseName);
                if (interceptor is not null) options.AddInterceptors(interceptor);
            });

            // Real Hangfire (AddHangfire/AddHangfireServer) is never registered under "Testing"
            // (Program.cs's guard) -- swap in the fake so WebhookEndpoints can still resolve
            // IBackgroundJobClient from DI.
            services.RemoveAll<IBackgroundJobClient>();
            services.AddSingleton<IBackgroundJobClient>(BackgroundJobClient);
        });
    }
}

/// <summary>
/// Records every job Hangfire's IBackgroundJobClient.Enqueue&lt;T&gt; extension would have
/// created, without needing a real Hangfire server/storage. BackgroundJobClientExtensions.Enqueue
/// calls client.Create(Job.FromExpression(methodCall), new EnqueuedState()) under the hood.
/// </summary>
internal sealed class FakeBackgroundJobClient : IBackgroundJobClient
{
    public List<Job> CreatedJobs { get; } = [];
    public bool FailNextCreate { get; set; }

    public string Create(Job job, IState state)
    {
        if (FailNextCreate)
        {
            FailNextCreate = false;
            throw new BackgroundJobClientException("Synthetic queue failure", new InvalidOperationException());
        }
        CreatedJobs.Add(job);
        return Guid.NewGuid().ToString("N");
    }

    public bool ChangeState(string jobId, IState state, string expectedState) => true;
}

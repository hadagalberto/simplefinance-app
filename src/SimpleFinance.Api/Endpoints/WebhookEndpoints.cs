using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hangfire;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using SimpleFinance.Application.Sync;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Persistence;
using SimpleFinance.Infrastructure.Pluggy;

namespace SimpleFinance.Api.Endpoints;

/// <summary>
/// SYNC-01's public webhook receiver -- a durable-queue endpoint per ARCHITECTURE.md Pattern 3:
/// validate (constant-time secret header, never HMAC -- no such scheme exists per
/// 02-RESEARCH.md), dedup by Pluggy's eventId, persist the raw WebhookEvent, enqueue a Hangfire
/// job, and return 2XX in well under Pluggy's 5-second retry-window budget. NO step in this
/// handler calls IFinancialDataProvider or ISyncReconciler directly -- all real reconciliation
/// work happens off the request thread in WebhookProcessorJob (Infrastructure.Jobs).
/// </summary>
public static class WebhookEndpoints
{
    private const int MaxPayloadBytes = 10 * 1024 * 1024;
    private static readonly UTF8Encoding WebhookEncoding = new(false, true);

    public static void MapWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/webhooks");

        group.MapPost("/pluggy", ReceivePluggyWebhookAsync)
            .AllowAnonymous()
            .RequireRateLimiting("webhook");
    }

    private static async Task<IResult> ReceivePluggyWebhookAsync(
        HttpRequest request,
        SimpleFinanceDbContext db,
        IOptions<PluggyOptions> pluggyOptions,
        IBackgroundJobClient backgroundJobClient,
        CancellationToken ct)
    {
        var options = pluggyOptions.Value;

        // T-02-12: missing header or mismatch -> 401, nothing persisted. Never ==/string.Equals
        // on secret material -- CryptographicOperations.FixedTimeEquals is constant-time.
        if (!IsAuthenticSecretHeader(request, options))
        {
            return Results.Unauthorized();
        }

        if (request.ContentLength > MaxPayloadBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        string rawBody;
        string eventId;
        string eventType;
        string? itemId = null;

        try
        {
            using var payload = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await request.Body.ReadAsync(buffer, ct)) != 0)
            {
                if (payload.Length + read > MaxPayloadBytes)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }
                payload.Write(buffer, 0, read);
            }

            var bytes = payload.GetBuffer().AsMemory(0, (int)payload.Length);
            if (bytes.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            {
                bytes = bytes[3..];
            }
            rawBody = WebhookEncoding.GetString(bytes.Span);
            using var document = JsonDocument.Parse(rawBody);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("eventId", out var eventIdProperty)
                || eventIdProperty.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(eventIdProperty.GetString()))
            {
                // Malformed payload -- should never happen from real Pluggy traffic, but never
                // let a malformed body crash the handler.
                return Results.BadRequest();
            }

            eventId = eventIdProperty.GetString()!;

            eventType = root.TryGetProperty("event", out var eventProperty)
                && eventProperty.ValueKind == JsonValueKind.String
                ? eventProperty.GetString() ?? string.Empty
                : string.Empty;

            // Optional/nullable -- not every event type carries itemId consistently
            // (02-RESEARCH.md).
            if (root.TryGetProperty("itemId", out var itemIdProperty) && itemIdProperty.ValueKind == JsonValueKind.String)
            {
                itemId = itemIdProperty.GetString();
            }
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return Results.BadRequest();
        }

        if (!IsValidWebhookField(eventId) || !IsValidWebhookField(eventType)
            || (itemId is not null && !IsValidWebhookField(itemId)))
        {
            return Results.BadRequest();
        }

        // T-02-13: idempotent no-op on replay -- still 2XX so Pluggy stops retrying
        // (ARCHITECTURE.md Pattern 3), but no second row and no second enqueue.
        if (await db.WebhookEvents.AnyAsync(e => e.EventId == eventId, ct))
        {
            return Results.Ok();
        }

        var now = DateTime.UtcNow;
        var webhookEvent = new WebhookEvent
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            EventType = eventType,
            PluggyItemId = itemId,
            PayloadJson = rawBody,
            ReceivedAt = now,
            Status = WebhookEventStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
        };

        db.WebhookEvents.Add(webhookEvent);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_WebhookEvents_EventId" })
        {
            // A simultaneous delivery won the insert and owns the enqueue.
            return Results.Ok();
        }

        // Detached from the HTTP request's lifetime -- CancellationToken.None is the Hangfire
        // convention here, matching IWebhookProcessor's own contract comment.
        try
        {
            backgroundJobClient.Enqueue<IWebhookProcessor>(p => p.ProcessAsync(webhookEvent.Id, CancellationToken.None));
        }
        catch (BackgroundJobClientException)
        {
            // A saved row without a job would make retries return 200 and leave the event
            // unprocessed. Release the deduplication entry when job creation reports failure.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            db.WebhookEvents.Remove(webhookEvent);
            await db.SaveChangesAsync(cleanup.Token);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Ok();
    }

    private static bool IsValidWebhookField(string value) =>
        !value.Contains('\0') && value.EnumerateRunes().Count() <= 64;

    private static bool IsAuthenticSecretHeader(HttpRequest request, PluggyOptions options)
    {
        if (!request.Headers.TryGetValue(options.WebhookSecretHeaderName, out var headerValues))
        {
            return false;
        }

        var presented = headerValues.ToString();
        var expected = options.WebhookSecretValue ?? string.Empty;

        if (string.IsNullOrEmpty(presented) || string.IsNullOrEmpty(expected))
        {
            return false;
        }

        var presentedBytes = Encoding.UTF8.GetBytes(presented);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);

        // Returns false immediately (still constant w.r.t. the SECRET content) when lengths
        // differ -- length itself is not sensitive, per CryptographicOperations' own contract.
        return CryptographicOperations.FixedTimeEquals(presentedBytes, expectedBytes);
    }
}

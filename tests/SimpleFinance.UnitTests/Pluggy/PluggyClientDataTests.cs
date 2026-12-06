using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SimpleFinance.Infrastructure.Pluggy;
using SimpleFinance.Infrastructure.Pluggy.Dtos;

namespace SimpleFinance.UnitTests.Pluggy;

/// <summary>
/// Covers PluggyClient's data-fetching surface (accounts, v2 cursor-paginated transactions,
/// investments) against synthetic sandbox-shaped fixtures -- no live Pluggy credentials needed
/// (02-CONTEXT.md's "Claude's Discretion" mocking note). Asserts all 3 &lt;behavior&gt; items from
/// 02-03-PLAN.md Task 1: cursor-following via response.next verbatim, empty-list-not-exception
/// on zero results, and null category/merchant tolerance (Pro-gating per 02-RESEARCH.md).
/// </summary>
public class PluggyClientDataTests
{
    private const string ApiKey = "test-api-key";

    private sealed class FixtureHandler(IReadOnlyDictionary<string, string> fixturesByPathAndQuery) : HttpMessageHandler
    {
        public List<string> RequestedPaths { get; } = [];
        public List<TrackingContent> Responses { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var pathAndQuery = request.RequestUri!.PathAndQuery;
            RequestedPaths.Add(pathAndQuery);
            if (RequestedPaths.Count > 6)
            {
                throw new InvalidOperationException("Test fixture request budget exceeded");
            }

            if (request.Method == HttpMethod.Post && pathAndQuery == "/auth")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PluggyAuthResponse(ApiKey)),
                });
            }

            if (fixturesByPathAndQuery.TryGetValue(pathAndQuery, out var json))
            {
                var content = new TrackingContent(json);
                Responses.Add(content);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = content,
                });
            }

            throw new InvalidOperationException($"No fixture registered for {request.Method} {pathAndQuery}");
        }
    }

    private sealed class TrackingContent(string json) : StringContent(json, Encoding.UTF8, "application/json")
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class FakeHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private static string ReadFixture(string fileName) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Pluggy", "Fixtures", fileName));

    private static PluggyClient CreateSut(IReadOnlyDictionary<string, string> fixturesByPathAndQuery, out FixtureHandler handler)
    {
        handler = new FixtureHandler(fixturesByPathAndQuery);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api-sandbox.pluggy.ai") };
        var options = Options.Create(new PluggyOptions { ClientId = "client-id", ClientSecret = "client-secret" });
        var apiKeyProvider = new PluggyApiKeyProvider(new FakeHttpClientFactory(httpClient), options);
        return new PluggyClient(httpClient, apiKeyProvider, options);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Redirect)]
    [InlineData(true, HttpStatusCode.TemporaryRedirect)]
    public async Task PluggyHttpClients_DoNotFollowRedirectsWithCredentials(bool redirectAuth, HttpStatusCode expectedStatus)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var host = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        host.Logging.ClearProviders();
        host.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = host.Build();
        var redirectHits = 0;
        app.MapPost("/auth", (HttpContext context) => redirectAuth
            ? Results.Redirect($"http://localhost:{context.Request.Host.Port}/untrusted", preserveMethod: true)
            : Results.Json(new { apiKey = ApiKey }));
        app.MapGet("/accounts", (HttpContext context) =>
            Results.Redirect($"http://localhost:{context.Request.Host.Port}/untrusted"));
        app.MapMethods("/untrusted", ["GET", "POST"], () =>
        {
            Interlocked.Increment(ref redirectHits);
            return Results.Json(new { results = Array.Empty<object>() });
        });
        await app.StartAsync(ct);

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Pluggy:ClientId"] = "synthetic-client-id",
            ["Pluggy:ClientSecret"] = "synthetic-client-secret",
        }).Build();
        var services = new ServiceCollection();
        services.AddPluggyClient(configuration);
        foreach (var clientName in new[] { PluggyApiKeyProvider.HttpClientName, nameof(PluggyClient) })
        {
            services.AddHttpClient(clientName, client => client.BaseAddress = new Uri(app.Urls.Single()))
                .ConfigurePrimaryHttpMessageHandler((handler, _) =>
                {
                    if (handler is HttpClientHandler clientHandler) clientHandler.UseProxy = false;
                    if (handler is SocketsHttpHandler socketsHandler) socketsHandler.UseProxy = false;
                })
                .AddHttpMessageHandler(() => new LoopbackOnlyHandler());
        }
        await using var provider = services.BuildServiceProvider();

        // RFC 9110 §15.4.8 preserves method and body on a 307. Following the auth redirect
        // would send the original credentials to another origin, and following the resource
        // redirect could forward the API key header.
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.GetRequiredService<PluggyClient>().GetAccountsAsync("synthetic", ct));
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(0, Volatile.Read(ref redirectHits));
    }

    [Theory]
    [InlineData("{}", null)]
    [InlineData("""{"accessToken":"synthetic-widget-value"}""", "synthetic-widget-value")]
    public async Task CreateConnectTokenAsync_RequiresATokenInTheProviderResponse(string json, string? expectedToken)
    {
        var sut = CreateSut(new Dictionary<string, string> { ["/connect_token"] = json }, out var handler);

        // The widget needs the nonempty token supplied by the fixture. An absent token
        // cannot initialize it, even when the provider answered with HTTP 200.
        if (expectedToken is null)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => sut.CreateConnectTokenAsync(null, CancellationToken.None));
        }
        else
        {
            Assert.Equal(expectedToken, await sut.CreateConnectTokenAsync(null, CancellationToken.None));
        }
        Assert.True(Assert.Single(handler.Responses).Disposed);
    }

    private sealed class LoopbackOnlyHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.IsLoopback != true)
            {
                throw new InvalidOperationException("A fixture request attempted to leave loopback.");
            }
            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task GetAccountsAsync_ReturnsAllAccountsFromFixture()
    {
        var fixtures = new Dictionary<string, string>
        {
            ["/accounts?itemId=item-001"] = ReadFixture("pluggy-account.json"),
        };
        var sut = CreateSut(fixtures, out _);

        var accounts = await sut.GetAccountsAsync("item-001", CancellationToken.None);

        Assert.Equal(2, accounts.Count);
        var bankAccount = Assert.Single(accounts, a => a.Type == "BANK");
        Assert.Null(bankAccount.CreditData);
        var creditAccount = Assert.Single(accounts, a => a.Type == "CREDIT");
        Assert.NotNull(creditAccount.CreditData);
        Assert.Equal("VISA", creditAccount.CreditData!.Brand);
    }

    [Fact]
    public async Task GetAccountsAsync_ZeroResults_ReturnsEmptyListNotException()
    {
        var fixtures = new Dictionary<string, string>
        {
            ["/accounts?itemId=item-empty"] = "{\"results\": []}",
        };
        var sut = CreateSut(fixtures, out _);

        var accounts = await sut.GetAccountsAsync("item-empty", CancellationToken.None);

        Assert.Empty(accounts);
    }

    [Fact]
    public async Task GetInvestmentsAsync_ReturnsAllInvestmentsFromFixture()
    {
        var fixtures = new Dictionary<string, string>
        {
            ["/investments?itemId=item-001"] = ReadFixture("pluggy-investment.json"),
        };
        var sut = CreateSut(fixtures, out _);

        var investments = await sut.GetInvestmentsAsync("item-001", CancellationToken.None);

        var investment = Assert.Single(investments);
        Assert.Equal("Tesouro Selic 2029", investment.Name);
        Assert.Equal("FIXED_INCOME", investment.Type);
    }

    [Fact]
    public async Task GetInvestmentsAsync_ZeroResults_ReturnsEmptyListNotException()
    {
        var fixtures = new Dictionary<string, string>
        {
            ["/investments?itemId=item-empty"] = "{\"results\": []}",
        };
        var sut = CreateSut(fixtures, out _);

        var investments = await sut.GetInvestmentsAsync("item-empty", CancellationToken.None);

        Assert.Empty(investments);
    }

    [Fact]
    public async Task GetTransactionsAsync_FollowsCursorAcrossTwoPages_AndStopsOnNullNext()
    {
        var fixtures = new Dictionary<string, string>
        {
            ["/v2/transactions?accountId=acc-bank-001"] = ReadFixture("pluggy-transaction-page-1.json"),
            ["/v2/transactions?accountId=acc-bank-001&after=cursor123"] = ReadFixture("pluggy-transaction-page-2.json"),
        };
        var sut = CreateSut(fixtures, out var handler);

        var transactions = await sut.GetTransactionsAsync("acc-bank-001", CancellationToken.None);

        Assert.Equal(4, transactions.Count);
        Assert.Contains(handler.RequestedPaths, p => p == "/v2/transactions?accountId=acc-bank-001");
        Assert.Contains(handler.RequestedPaths, p => p == "/v2/transactions?accountId=acc-bank-001&after=cursor123");
        Assert.Equal(2, handler.Responses.Count);
        Assert.All(handler.Responses, content => Assert.True(content.Disposed));
    }

    [Fact]
    public async Task GetTransactionsAsync_RejectsARepeatedCursorWithoutFetchingItAgain()
    {
        const string first = "/v2/transactions?accountId=synthetic";
        const string next = "/v2/transactions?accountId=synthetic&after=round-trip";
        const string page = "{\"results\":[],\"next\":\"?accountId=synthetic&after=round-trip\"}";
        var sut = CreateSut(new Dictionary<string, string> { [first] = page, [next] = page }, out var handler);

        // A repeated request address in a cursor chain cannot advance to a new page.
        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.GetTransactionsAsync("synthetic", CancellationToken.None));
        Assert.Equal(["/auth", first, next], handler.RequestedPaths);
        Assert.All(handler.Responses, content => Assert.True(content.Disposed));
    }

    [Theory]
    [InlineData("{\"results\":null}")]
    [InlineData("{\"results\":[],\"next\":\"/unrelated\"}")]
    public async Task GetTransactionsAsync_RejectsMalformedPagesWithoutMakingAnotherRequest(string json)
    {
        const string first = "/v2/transactions?accountId=synthetic";
        var sut = CreateSut(new Dictionary<string, string> { [first] = json }, out var handler);

        // The v2 response contract uses an array and a query-only next value or null.
        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.GetTransactionsAsync("synthetic", CancellationToken.None));
        Assert.Equal(["/auth", first], handler.RequestedPaths);
        Assert.True(Assert.Single(handler.Responses).Disposed);
    }

    [Fact]
    public async Task GetTransactionsAsync_TransactionWithNullCategoryAndMerchant_DeserializesWithoutThrowing()
    {
        var fixtures = new Dictionary<string, string>
        {
            ["/v2/transactions?accountId=acc-bank-001"] = ReadFixture("pluggy-transaction-page-1.json"),
            ["/v2/transactions?accountId=acc-bank-001&after=cursor123"] = ReadFixture("pluggy-transaction-page-2.json"),
        };
        var sut = CreateSut(fixtures, out _);

        var transactions = await sut.GetTransactionsAsync("acc-bank-001", CancellationToken.None);

        var installmentTxn = Assert.Single(transactions, t => t.Id == "txn-003");
        Assert.Null(installmentTxn.Category);
        Assert.Null(installmentTxn.CategoryId);
        Assert.Null(installmentTxn.MerchantName);
        Assert.Null(installmentTxn.MerchantDocument);
        Assert.NotNull(installmentTxn.CreditCardMetadata);
        Assert.Equal(2, installmentTxn.CreditCardMetadata!.InstallmentNumber);
        Assert.Equal(6, installmentTxn.CreditCardMetadata.TotalInstallments);
    }
}

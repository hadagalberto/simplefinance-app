using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Persistence;
using SimpleFinance.UnitTests.Goals;

namespace SimpleFinance.UnitTests.Import;

/// <summary>POST /api/accounts/manual, POST /api/accounts/{id}/import and DELETE /api/accounts/{id}.</summary>
public class StatementImportEndpointsTests
{
    private const string Csv = """
        Data;Descrição;Valor
        01/12/2026;Café;-8,50
        01/12/2026;Café;-8,50
        05/12/2026;Salário;3000,00
        """;

    [Fact]
    public async Task ImportCsv_AddsTransactions_MovesBalance_AndSkipsThemOnReimport()
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();
        var token = await SetupAndLoginAsync(client);
        var accountId = await CreateManualAccountAsync(client, token, "Conta da cooperativa", "Bank", 100m);

        var first = await ImportAsync(client, token, accountId, Csv, "extrato.csv");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        // Two identical coffees on the same day are two purchases.
        Assert.Equal(3, firstBody.GetProperty("imported").GetInt32());
        Assert.Equal(0, firstBody.GetProperty("duplicates").GetInt32());
        Assert.Equal(100m - 8.5m - 8.5m + 3000m, firstBody.GetProperty("balance").GetDecimal());

        var second = await ImportAsync(client, token, accountId, Csv, "extrato.csv");
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, secondBody.GetProperty("imported").GetInt32());
        Assert.Equal(3, secondBody.GetProperty("duplicates").GetInt32());
        Assert.Equal(3083m, secondBody.GetProperty("balance").GetDecimal());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        var transactions = await db.Transactions.Where(t => t.AccountId == accountId).OrderBy(t => t.Amount).ToListAsync();
        Assert.Equal(3, transactions.Count);
        Assert.Equal(TransactionType.Debit, transactions[0].Type);
        Assert.Equal(TransactionType.Credit, transactions[2].Type);
        Assert.All(transactions, t => Assert.StartsWith("import:", t.PluggyTransactionId));
    }

    [Fact]
    public async Task ImportCardCsv_WithInvertedSigns_TurnsPositivePurchasesIntoDebits()
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();
        var token = await SetupAndLoginAsync(client);
        var accountId = await CreateManualAccountAsync(client, token, "Cartão", "Credit", null);

        var response = await ImportAsync(client, token, accountId,
            "date,title,amount\n2026-12-03,Restaurante,89.90\n2026-12-04,Estorno,-10.00\n", "fatura.csv", invertSigns: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        var amounts = await db.Transactions.Where(t => t.AccountId == accountId).OrderBy(t => t.Date).Select(t => t.Amount).ToListAsync();
        Assert.Equal([-89.90m, 10m], amounts);
        Assert.Equal(-79.90m, (await db.Accounts.SingleAsync(a => a.Id == accountId)).Balance);
    }

    [Fact]
    public async Task Import_IntoPluggyAccount_OrUnreadableFile_Returns400WithACode()
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();
        var token = await SetupAndLoginAsync(client);
        var manualId = await CreateManualAccountAsync(client, token, "Manual", "Bank", null);

        Guid pluggyId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
            var userId = (await db.Users.SingleAsync()).Id;
            var account = new Account
            {
                Id = Guid.NewGuid(), UserId = userId, ConnectionId = Guid.NewGuid(), PluggyAccountId = "pluggy-1",
                Type = AccountType.Bank, Subtype = AccountSubtype.CheckingAccount, Name = "Banco", CurrencyCode = "BRL",
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            };
            db.Accounts.Add(account);
            await db.SaveChangesAsync();
            pluggyId = account.Id;
        }

        var intoPluggy = await ImportAsync(client, token, pluggyId, Csv, "extrato.csv");
        var unreadable = await ImportAsync(client, token, manualId, "nada,aqui\n1,2\n", "extrato.csv");

        Assert.Equal(HttpStatusCode.BadRequest, intoPluggy.StatusCode);
        Assert.Equal("account_not_manual", (await intoPluggy.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, unreadable.StatusCode);
        Assert.Equal("csv_columns", (await unreadable.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task DeleteManualAccount_HidesItAndItsTransactions()
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();
        var token = await SetupAndLoginAsync(client);
        var accountId = await CreateManualAccountAsync(client, token, "Para apagar", "Bank", null);
        await ImportAsync(client, token, accountId, Csv, "extrato.csv");

        var response = await client.SendAsync(Authed(HttpMethod.Delete, $"/api/accounts/{accountId}", token));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var accounts = await (await client.SendAsync(Authed(HttpMethod.Get, "/api/accounts", token)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(accounts.EnumerateArray());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        Assert.False(await db.Transactions.AnyAsync(t => t.AccountId == accountId));
    }

    [Fact]
    public async Task CreateManualAccount_InvalidType_Returns400()
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();
        var token = await SetupAndLoginAsync(client);

        var response = await client.SendAsync(Authed(HttpMethod.Post, "/api/accounts/manual", token,
            new { name = "X", type = "Savings", balance = (decimal?)null }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<Guid> CreateManualAccountAsync(HttpClient client, string token, string name, string type, decimal? balance)
    {
        var response = await client.SendAsync(Authed(HttpMethod.Post, "/api/accounts/manual", token, new { name, type, balance }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("isManual").GetBoolean());
        return body.GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> ImportAsync(
        HttpClient client, string token, Guid accountId, string content, string fileName, bool invertSigns = false)
    {
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", fileName },
            { new StringContent(invertSigns ? "true" : "false"), "invertSigns" },
        };
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/accounts/{accountId}/import") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private static async Task<string> SetupAndLoginAsync(HttpClient client)
    {
        await client.PostAsJsonAsync("/api/auth/setup", new { name = "Owner", email = "owner@example.com", password = "correcthorsebatterystaple" });
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email = "owner@example.com", password = "correcthorsebatterystaple" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
    }

    private static HttpRequestMessage Authed(HttpMethod method, string path, string token, object? payload = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (payload is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        }
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }
}

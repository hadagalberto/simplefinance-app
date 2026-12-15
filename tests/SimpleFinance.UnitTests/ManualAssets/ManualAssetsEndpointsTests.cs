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

namespace SimpleFinance.UnitTests.ManualAssets;

/// <summary>
/// GET/POST/PUT/DELETE /api/manual-assets: assets and liabilities entered by hand. Uses the
/// same InMemory WebApplicationFactory as the goals endpoints.
/// </summary>
public class ManualAssetsEndpointsTests
{
    private const string SetupEmail = "owner@example.com";
    private const string SetupPassword = "correcthorsebatterystaple";

    [Fact]
    public async Task List_NoAuthToken_Returns401()
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/manual-assets");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CreateUpdateAndDelete_RoundTripThroughTheList()
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();
        var token = await SetupAndLoginAsync(client);

        var created = await client.SendAsync(Authed(HttpMethod.Post, "/api/manual-assets", token, new
        {
            name = "  Apartamento  ",
            kind = "asset",
            category = "realEstate",
            value = 450000.50m,
            valuedAt = "2026-11-30",
            notes = "Avaliação do banco",
        }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = createdBody.GetProperty("id").GetGuid();
        Assert.Equal("Apartamento", createdBody.GetProperty("name").GetString());
        Assert.Equal("Asset", createdBody.GetProperty("kind").GetString());
        Assert.Equal("RealEstate", createdBody.GetProperty("category").GetString());
        Assert.Equal(new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc), createdBody.GetProperty("valuedAt").GetDateTime().ToUniversalTime());

        var updated = await client.SendAsync(Authed(HttpMethod.Put, $"/api/manual-assets/{id}", token, new
        {
            name = "Financiamento do apartamento",
            kind = "Liability",
            category = "Financing",
            value = 300000m,
            valuedAt = (DateTime?)null,
            notes = "  ",
        }));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedBody = await updated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Liability", updatedBody.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, updatedBody.GetProperty("notes").ValueKind);

        var list = await (await client.SendAsync(Authed(HttpMethod.Get, "/api/manual-assets", token)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var item = Assert.Single(list.EnumerateArray());
        Assert.Equal(300000m, item.GetProperty("value").GetDecimal());

        var deleted = await client.SendAsync(Authed(HttpMethod.Delete, $"/api/manual-assets/{id}", token));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var afterDelete = await (await client.SendAsync(Authed(HttpMethod.Get, "/api/manual-assets", token)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(afterDelete.EnumerateArray());

        // Soft delete: the row stays for backups and history, hidden from the API.
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        var row = await db.ManualAssets.IgnoreQueryFilters().SingleAsync(a => a.Id == id);
        Assert.NotNull(row.DeletedAt);
    }

    [Theory]
    [InlineData("", "Asset", "Vehicle", 1)]
    [InlineData("Carro", "Gift", "Vehicle", 1)]
    [InlineData("Carro", "1", "Vehicle", 1)]
    [InlineData("Carro", "Asset", "Boat", 1)]
    [InlineData("Carro", "Asset", "99", 1)]
    [InlineData("Carro", "Asset", "Vehicle", -1)]
    public async Task Create_InvalidFields_Returns400(string name, string kind, string category, decimal value)
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();
        var token = await SetupAndLoginAsync(client);

        var response = await client.SendAsync(Authed(HttpMethod.Post, "/api/manual-assets", token,
            new { name, kind, category, value, valuedAt = (DateTime?)null, notes = (string?)null }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UpdateAndDelete_AnotherUsersEntry_Returns404()
    {
        using var factory = new GoalsApiFactory();
        using var client = factory.CreateClient();
        var token = await SetupAndLoginAsync(client);

        var foreignId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
            db.ManualAssets.Add(new ManualAsset
            {
                Id = foreignId,
                UserId = Guid.NewGuid(),
                Name = "Not yours",
                Kind = ManualAssetKind.Asset,
                Category = ManualAssetCategory.Vehicle,
                Value = 1m,
                ValuedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var update = await client.SendAsync(Authed(HttpMethod.Put, $"/api/manual-assets/{foreignId}", token, new
        {
            name = "Mine now", kind = "Asset", category = "Vehicle", value = 2m, valuedAt = (DateTime?)null, notes = (string?)null,
        }));
        var delete = await client.SendAsync(Authed(HttpMethod.Delete, $"/api/manual-assets/{foreignId}", token));
        var list = await (await client.SendAsync(Authed(HttpMethod.Get, "/api/manual-assets", token)))
            .Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Empty(list.EnumerateArray());
    }

    private static async Task<string> SetupAndLoginAsync(HttpClient client)
    {
        await client.PostAsJsonAsync("/api/auth/setup", new { name = "Owner", email = SetupEmail, password = SetupPassword });
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("accessToken").GetString()!;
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

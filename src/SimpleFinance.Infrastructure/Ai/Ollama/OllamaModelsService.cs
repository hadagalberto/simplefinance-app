using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using SimpleFinance.Infrastructure.Ai.Routing;

namespace SimpleFinance.Infrastructure.Ai.Ollama;

/// <summary>Result of GET /api/ai/ollama/models: whether the server answered, and its models as routable names.</summary>
public sealed record OllamaModelsResult(bool Reachable, IReadOnlyList<string> Models);

/// <summary>
/// Lists the models installed on the local Ollama server (<c>GET api/tags</c>) so Settings → IA can
/// suggest them and show whether the server is reachable. Each name comes back already prefixed with
/// <c>ollama/</c>, ready to paste into a model field. Any failure (server down, timeout, bad JSON)
/// reads as not reachable — it never throws, because Ollama is optional.
/// </summary>
public sealed class OllamaModelsService(HttpClient httpClient, ILogger<OllamaModelsService> logger)
{
    private const int MaxModels = 100;

    public async Task<OllamaModelsResult> ListAsync(CancellationToken ct)
    {
        try
        {
            var body = await httpClient.GetFromJsonAsync<TagsResponse>("api/tags", ct);
            var models = (body?.Models ?? [])
                .Select(m => m.Name?.Trim())
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => LlmProviderResolver.OllamaPrefix + n)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(MaxModels)
                .ToList();

            return new OllamaModelsResult(true, models);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            logger.LogInformation("Ollama is not reachable: {Message}", ex.Message);
            return new OllamaModelsResult(false, []);
        }
    }

    /// <summary>The configured server root, normalized to end with a slash so relative paths resolve under it.</summary>
    public static Uri ServerRoot(string baseUrl)
    {
        var root = baseUrl.Trim();
        if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) || root.EndsWith("/v1/", StringComparison.OrdinalIgnoreCase))
        {
            root = root.TrimEnd('/')[..^"/v1".Length];
        }

        return new Uri(root.EndsWith('/') ? root : root + "/");
    }

    private sealed record TagsResponse([property: JsonPropertyName("models")] List<TagModel>? Models);

    private sealed record TagModel([property: JsonPropertyName("name")] string? Name);
}

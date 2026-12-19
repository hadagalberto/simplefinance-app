using System.Text.Json;
using System.Text.Json.Serialization;
using SimpleFinance.Application.Ai.Usage;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Ai.OpenAiCompatible;
using SimpleFinance.Infrastructure.Ai.Routing;
using SimpleFinance.Infrastructure.Persistence;

namespace SimpleFinance.Infrastructure.Ai.Ollama;

/// <summary>
/// Local chat over Ollama's OpenAI-compatible <c>POST /v1/chat/completions</c>. Selected by
/// <c>RoutingLlmClient</c> for any model name starting with <c>ollama/</c>; the prefix is stripped
/// before sending, so <c>ollama/qwen2.5:7b</c> asks the server for <c>qwen2.5:7b</c>.
/// <para>
/// Differences from the cloud clients: there is no API key (Ollama has no auth), the monthly budget
/// guard is skipped because a local call costs nothing and never leaves the server, and the
/// non-streaming HttpClient uses a long timeout instead of the standard resilience handler (local
/// models on a CPU are slow). PII redaction and usage recording still run, so token counts show up
/// under Settings → IA with an estimated cost of zero.
/// </para>
/// </summary>
public sealed class OllamaLlmClient : OpenAiCompatibleLlmClient
{
    /// <summary>Named relaxed-timeout HttpClient for Ollama SSE.</summary>
    public const string StreamingHttpClientName = "OllamaStreaming";

    private static readonly JsonSerializerOptions OmitNulls = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public OllamaLlmClient(
        HttpClient httpClient,
        IHttpClientFactory httpClientFactory,
        IPiiRedactor redactor,
        IAiBudgetGuard budgetGuard,
        IAiUsageRecorder usageRecorder,
        SimpleFinanceDbContext db)
        : base(httpClient, httpClientFactory, redactor, budgetGuard, usageRecorder, db)
    {
    }

    protected override AiProvider Provider => AiProvider.Ollama;

    protected override string ProviderName => "Ollama";

    protected override string StreamingClientName => StreamingHttpClientName;

    protected override JsonSerializerOptions? SerializerOptions => OmitNulls;

    protected override bool EnforcesBudget => false;

    protected override string WireModelName(string model) => LlmProviderResolver.StripOllamaPrefix(model);

    /// <summary>The OpenAI-compatible root under the configured Ollama server root.</summary>
    public static Uri ChatBaseAddress(string serverRoot) => new(OllamaModelsService.ServerRoot(serverRoot), "v1/");
}

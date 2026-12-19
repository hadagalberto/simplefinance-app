using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SimpleFinance.Application.Ai;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Ai;
using SimpleFinance.Infrastructure.Ai.Ollama;
using static SimpleFinance.UnitTests.Ai.ProviderClientTestSupport;

namespace SimpleFinance.UnitTests.Ai;

/// <summary>
/// Local Ollama chat client (OpenAI-compatible, shares the DeepSeek base). Fake handler, no network:
/// posts to v1/chat/completions, strips the ollama/ prefix on the wire, never consults the cloud
/// budget guard, still redacts and records usage as Ollama. Plus the model-list service and the
/// zero-cost estimate.
/// </summary>
public class OllamaLlmClientTests
{
    private const string CannedResponseJson = """
        {
          "choices": [ { "index": 0, "message": { "content": "Resposta local" }, "finish_reason": "stop" } ],
          "usage": { "prompt_tokens": 40, "completion_tokens": 7, "total_tokens": 47 }
        }
        """;

    private static readonly Uri BaseAddress = OllamaLlmClient.ChatBaseAddress("http://localhost:11434/");

    private static OllamaLlmClient CreateClient(
        CapturingHandler handler,
        Infrastructure.Persistence.SimpleFinanceDbContext db,
        Application.Ai.Usage.IAiBudgetGuard guard,
        RecordingUsageRecorder recorder,
        SingleClientFactory? factory = null)
    {
        var httpClient = new HttpClient(handler, disposeHandler: false) { BaseAddress = BaseAddress };
        return new OllamaLlmClient(httpClient, factory ?? new SingleClientFactory(handler, BaseAddress), new PiiRedactor(), guard, recorder, db);
    }

    private static LlmChatRequest Request(string content, string model = "ollama/qwen2.5:7b") =>
        new(model, [new LlmMessage("user", content)], AiFeature.Categorization);

    [Fact]
    public async Task ChatAsync_PostsToV1ChatCompletions_StripsPrefix_AndRecordsOllamaUsage()
    {
        using var handler = new CapturingHandler(CannedResponseJson);
        await using var db = CreateDbWithUser();
        var recorder = new RecordingUsageRecorder();
        var client = CreateClient(handler, db, new PassThroughBudgetGuard(), recorder);

        var result = await client.ChatAsync(Request("Olá"), CancellationToken.None);

        Assert.Equal("http://localhost:11434/v1/chat/completions", handler.LastRequest!.RequestUri!.ToString());
        Assert.Null(handler.LastRequest.Headers.Authorization);
        using var body = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("qwen2.5:7b", body.RootElement.GetProperty("model").GetString());
        Assert.False(body.RootElement.TryGetProperty("tool_choice", out _));
        Assert.Equal("Resposta local", result.Content);
        Assert.Equal(AiProvider.Ollama, recorder.LastProvider);
        Assert.Equal("ollama/qwen2.5:7b", recorder.LastModel);
        Assert.Equal(40, recorder.LastPromptTokens);
    }

    [Fact]
    public async Task ChatAsync_IgnoresTheCloudBudgetGuard()
    {
        using var handler = new CapturingHandler(CannedResponseJson);
        await using var db = CreateDbWithUser();
        var client = CreateClient(handler, db, new ThrowingBudgetGuard(), new RecordingUsageRecorder());

        var result = await client.ChatAsync(Request("x"), CancellationToken.None);

        Assert.Equal("Resposta local", result.Content);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task ChatAsync_StillRedactsPii()
    {
        using var handler = new CapturingHandler(CannedResponseJson);
        await using var db = CreateDbWithUser();
        var client = CreateClient(handler, db, new PassThroughBudgetGuard(), new RecordingUsageRecorder());

        await client.ChatAsync(Request("Pix para CPF 123.456.789-09"), CancellationToken.None);

        Assert.DoesNotContain("123.456.789", handler.LastRequestBody);
    }

    [Fact]
    public async Task ChatStreamAsync_UsesNamedStreamingClient_WithoutBudgetGuard()
    {
        const string sse = """
            data: {"choices":[{"index":0,"delta":{"content":"Ol"},"finish_reason":null}]}

            data: {"choices":[{"index":0,"delta":{"content":"á"},"finish_reason":"stop"}]}

            data: {"choices":[],"usage":{"prompt_tokens":5,"completion_tokens":2,"total_tokens":7}}

            data: [DONE]

            """;
        using var handler = new CapturingHandler(sse, "text/event-stream");
        await using var db = CreateDbWithUser();
        var recorder = new RecordingUsageRecorder();
        var factory = new SingleClientFactory(handler, BaseAddress);
        var client = CreateClient(handler, db, new ThrowingBudgetGuard(), recorder, factory);

        var text = "";
        await foreach (var chunk in client.ChatStreamAsync(Request("oi"), CancellationToken.None))
        {
            text += chunk.ContentDelta;
        }

        Assert.Equal([OllamaLlmClient.StreamingHttpClientName], factory.RequestedNames);
        Assert.Equal("Olá", text);
        Assert.Equal(AiProvider.Ollama, recorder.LastProvider);
    }

    [Theory]
    [InlineData("http://localhost:11434", "http://localhost:11434/")]
    [InlineData("http://ollama:11434/", "http://ollama:11434/")]
    [InlineData("http://ollama:11434/v1", "http://ollama:11434/")]
    [InlineData("http://ollama:11434/v1/", "http://ollama:11434/")]
    public void ServerRoot_NormalizesTheConfiguredUrl(string configured, string expected)
    {
        Assert.Equal(expected, OllamaModelsService.ServerRoot(configured).ToString());
        Assert.Equal(expected + "v1/", OllamaLlmClient.ChatBaseAddress(configured).ToString());
    }

    [Fact]
    public async Task ListModels_ReturnsPrefixedSortedNames_WhenTheServerAnswers()
    {
        const string tags = """
            { "models": [ { "name": "qwen2.5:7b" }, { "name": "llama3.1:latest" }, { "name": "qwen2.5:7b" } ] }
            """;
        using var handler = new CapturingHandler(tags);
        var service = new OllamaModelsService(
            new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost:11434/") },
            NullLogger<OllamaModelsService>.Instance);

        var result = await service.ListAsync(CancellationToken.None);

        Assert.Equal("http://localhost:11434/api/tags", handler.LastRequest!.RequestUri!.ToString());
        Assert.True(result.Reachable);
        Assert.Equal(["ollama/llama3.1:latest", "ollama/qwen2.5:7b"], result.Models);
    }

    [Fact]
    public async Task ListModels_ReportsUnreachable_InsteadOfThrowing()
    {
        var service = new OllamaModelsService(
            new HttpClient(new FailingHandler(), disposeHandler: true) { BaseAddress = new Uri("http://localhost:11434/") },
            NullLogger<OllamaModelsService>.Instance);

        var result = await service.ListAsync(CancellationToken.None);

        Assert.False(result.Reachable);
        Assert.Empty(result.Models);
    }

    [Fact]
    public void CostEstimator_LocalModelsAreFree()
    {
        var estimator = new AiCostEstimator(
            Options.Create(new AiOptions()),
            NullLogger<AiCostEstimator>.Instance);

        Assert.Equal(0m, estimator.Estimate("ollama/qwen2.5:7b", 1_000_000, 1_000_000));
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Connection refused", null, HttpStatusCode.ServiceUnavailable);
    }
}

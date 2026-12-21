using SimpleFinance.Domain.Enums;

namespace SimpleFinance.Infrastructure.Ai.Routing;

/// <summary>
/// Pure model-name → chat provider rule. There is no separate "provider" setting: the user switches
/// provider by typing a model name in Settings → IA.
/// <list type="bullet">
///   <item><c>ollama/*</c> (case-insensitive) → <see cref="AiProvider.Ollama"/>, the local server. Checked
///   before the OpenRouter slug rule, so <c>ollama/qwen2.5:7b</c> never leaves the machine;</item>
///   <item><c>claude-*</c> (case-insensitive) → <see cref="AiProvider.Anthropic"/>;</item>
///   <item>any name containing <c>/</c> (OpenRouter <c>vendor/model</c> slugs, e.g.
///   <c>anthropic/claude-sonnet-5-5</c>) → <see cref="AiProvider.OpenRouter"/>. Checked first, so a
///   slug always goes to OpenRouter even when its model part starts with <c>claude-</c>;</item>
///   <item>anything else → <see cref="AiProvider.DeepSeek"/> (the historical default).</item>
/// </list>
/// </summary>
public static class LlmProviderResolver
{
    /// <summary>Model-name prefix that routes a call to the local Ollama server.</summary>
    public const string OllamaPrefix = "ollama/";

    /// <summary>The Ollama model name to send on the wire: the name without the <c>ollama/</c> prefix.</summary>
    public static string StripOllamaPrefix(string model)
    {
        var name = model.Trim();
        return name.StartsWith(OllamaPrefix, StringComparison.OrdinalIgnoreCase)
            ? name[OllamaPrefix.Length..]
            : name;
    }

    public static AiProvider Resolve(string? model)
    {
        var name = model?.Trim() ?? string.Empty;

        if (name.StartsWith(OllamaPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return AiProvider.Ollama;
        }

        if (name.Contains('/'))
        {
            return AiProvider.OpenRouter;
        }

        if (name.StartsWith("claude-", StringComparison.OrdinalIgnoreCase))
        {
            return AiProvider.Anthropic;
        }

        return AiProvider.DeepSeek;
    }
}

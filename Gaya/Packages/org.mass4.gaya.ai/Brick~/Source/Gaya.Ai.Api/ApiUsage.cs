using System.ClientModel.Primitives;
using OpenAI.Chat;

namespace Gaya.Ai.Api;

/// <summary>Reads tokens, money and the reasoning of compatible servers from an update.</summary>
static class ApiUsage
{
    public static TokenUsage Count(UsageDetails details, ModelPrice? price, decimal? reported)
    {
        var cached = details.CachedInputTokenCount ?? 0;
        var input = Math.Max((details.InputTokenCount ?? 0) - cached, 0);
        var output = details.OutputTokenCount ?? 0;
        var cost = reported ?? (price is null
            ? null
            : ((input * price.Input) + (cached * (price.CachedInput ?? price.Input)) + (output * price.Output))
              / 1_000_000m);
        return new TokenUsage(input, cached, output, cost);
    }

    /// <summary>The cost OpenRouter adds to the usage, or null.</summary>
    public static decimal? Cost(ChatResponseUpdate update) =>
        update.RawRepresentation is StreamingChatCompletionUpdate { Usage: { } usage }
        && Written(usage)?["cost"] is JsonValue value && value.TryGetValue<decimal>(out var cost)
            ? cost
            : null;

    /// <summary>The reasoning text servers put beside the answer, which the OpenAI client does not know.</summary>
    public static string? Reasoning(ChatResponseUpdate update)
    {
        var delta = update.RawRepresentation is StreamingChatCompletionUpdate raw
            && Written(raw)?["choices"] is JsonArray { Count: > 0 } choices
                ? choices[0]?["delta"] as JsonObject
                : null;
        return Text(delta, "reasoning") ?? Text(delta, "reasoning_content");
    }

    static string? Text(JsonObject? from, string name) =>
        from?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    static JsonNode? Written<T>(T model) where T : IPersistableModel<T> =>
        JsonNode.Parse(ModelReaderWriter.Write(model, ModelReaderWriterOptions.Json).ToString());
}

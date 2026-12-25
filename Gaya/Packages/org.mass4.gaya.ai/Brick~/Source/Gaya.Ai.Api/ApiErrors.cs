using System.ClientModel;
using Anthropic.Exceptions;

namespace Gaya.Ai.Api;

/// <summary>Turns whatever a model API throws into words for the user, without the key.</summary>
static class ApiErrors
{
    public static AgentException Explain(Exception error, Endpoint endpoint, string? key)
    {
        if (error is AgentException known)
        {
            return known;
        }

        var status = Status(error);
        var detail = Redact(error.Message, key);
        var message = status switch
        {
            // The body of a refusal can quote part of the key, so it is left out.
            401 or 403 => $"{endpoint.Name} refused the key in {endpoint.KeyVariable}.",
            429 => $"{endpoint.Name}: the rate or spending limit is reached. Try again later.",
            _ when status == 413 || IsTooLong(detail) =>
                "The conversation is too long for this model. Start a new one or choose a model with more context.",
            _ => $"{endpoint.Name}: {detail}",
        };
        return new AgentException(message) { SignInNeeded = status is 401 };
    }

    static int Status(Exception error) => error switch
    {
        AnthropicApiException api => (int)api.StatusCode,
        ClientResultException client => client.Status,
        HttpRequestException { StatusCode: { } code } => (int)code,
        _ => 0,
    };

    public static string Redact(string text, string? key) =>
        string.IsNullOrEmpty(key) || key.Length < 6 ? text : text.Replace(key, "[key]", StringComparison.Ordinal);

    static bool IsTooLong(string text) => new[] { "prompt is too long", "context_length", "context length" }
        .Any(part => text.Contains(part, StringComparison.OrdinalIgnoreCase));
}

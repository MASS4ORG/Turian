namespace Gaya.Ai;

/// <summary>A model API the user added.</summary>
/// <param name="Name">What the user sees; it also names the provider, so it has to be unique.</param>
/// <param name="BaseAddress">The address up to the version, such as <c>https://example.com/v1</c>.</param>
/// <param name="KeyVariable">The environment variable that holds the key; empty for a server without one.</param>
/// <param name="IsAnthropic">Whether it speaks Anthropic's protocol instead of OpenAI's.</param>
public sealed record ApiEndpoint(string Name, string BaseAddress, string KeyVariable = "", bool IsAnthropic = false)
{
    /// <summary>The id of the provider made from it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Id => IdPrefix + Name;

    /// <summary>What the ids of all API providers start with.</summary>
    public const string IdPrefix = "api:";
}

/// <summary>An API the studio knows, offered when the user adds a provider.</summary>
/// <param name="Endpoint">Its address and usual key variable.</param>
/// <param name="Icon">Its logo.</param>
/// <param name="KeyPage">Where the user gets a key, or null for a local server.</param>
public sealed record ApiPreset(ApiEndpoint Endpoint, string Icon, string? KeyPage = null)
{
    /// <summary>The known APIs.</summary>
    public static IReadOnlyList<ApiPreset> All { get; } =
    [
        new(new("Anthropic API", "https://api.anthropic.com", "ANTHROPIC_API_KEY", true), Icons.AiAnthropic,
            "https://platform.claude.com/settings/keys"),
        new(new("OpenAI API", "https://api.openai.com/v1", "OPENAI_API_KEY"), Icons.AiOpenAi,
            "https://platform.openai.com/api-keys"),
        new(new("OpenRouter", "https://openrouter.ai/api/v1", "OPENROUTER_API_KEY"), Icons.AiOpenRouter,
            "https://openrouter.ai/keys"),
        new(new("Ollama", "http://localhost:11434/v1"), Icons.AiOllama),
        new(new("LM Studio", "http://localhost:1234/v1"), Icons.AiLmStudio),
    ];

    /// <summary>The known API at an address, or null.</summary>
    /// <param name="baseAddress">The address.</param>
    public static ApiPreset? At(string baseAddress) => All.FirstOrDefault(p =>
        p.Endpoint.BaseAddress.Equals(baseAddress.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
}

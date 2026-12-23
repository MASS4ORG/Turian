namespace Gaya.Ai.Api;

/// <summary>One API an agent talks to, as the settings describe it.</summary>
sealed record Endpoint(string Id, string Name, bool IsAnthropic, string BaseAddress, string KeyVariable,
    IReadOnlyList<string> Models, IReadOnlyList<ModelPrice> Prices, string? KeyPage = null)
{
    public string Icon => ApiPreset.At(BaseAddress)?.Icon ?? Icons.Chat;

    /// <summary>The APIs the user added, with the models and prices they set.</summary>
    public static IReadOnlyList<Endpoint> From(AiSettings settings) =>
    [
        .. settings.Endpoints.Where(static e => e is { Name.Length: > 0 }).DistinctBy(static e => e.Id).Select(e =>
        {
            var options = settings.OptionsFor(e.Id);
            return new Endpoint(e.Id, e.Name, e.IsAnthropic, e.BaseAddress.Trim(), e.KeyVariable.Trim(),
                options.CustomModels, options.Prices, ApiPreset.At(e.BaseAddress)?.KeyPage);
        }),
    ];

    /// <summary>Why the endpoint must not be called, or null. A message never repeats what the user typed.</summary>
    public string? Problem(Func<string, string?> environment)
    {
        if (!IsAllowed(BaseAddress))
        {
            return "The base address has to be https, or http on this computer, without a user name.";
        }

        if (KeyVariable.Length == 0)
        {
            return null;
        }

        if (!Regex.IsMatch(KeyVariable, "^[A-Za-z_][A-Za-z0-9_]*$"))
        {
            return "The key setting takes the name of an environment variable, not the key.";
        }

        return string.IsNullOrWhiteSpace(environment(KeyVariable))
            ? $"Set the environment variable {KeyVariable} and restart the studio."
            : null;
    }

    static bool IsAllowed(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.UserInfo.Length == 0
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    public string? Key(Func<string, string?> environment) =>
        KeyVariable.Length == 0 ? null : environment(KeyVariable)?.Trim();
}

/// <summary>What the providers take from the computer; tests replace it.</summary>
/// <param name="Handler">Sends the requests; it must not follow redirects, which would repeat a key elsewhere.</param>
/// <param name="Environment">Reads an environment variable.</param>
/// <param name="HistoryFolder">Where conversations are kept.</param>
sealed record ApiHost(HttpMessageHandler Handler, Func<string, string?> Environment, string HistoryFolder)
{
    static readonly HttpClientHandler Network = new() { AllowAutoRedirect = false };

    public static ApiHost Default { get; } = new(Network, System.Environment.GetEnvironmentVariable,
        Path.Combine(GayaConfig.Directory, "ai", "api"));

    /// <summary>The key variables of every endpoint, which commands must not inherit.</summary>
    public IReadOnlyList<string> KeyVariables { get; init; } = ["ANTHROPIC_API_KEY", "OPENAI_API_KEY"];

    public HttpClient Client() => new(Handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(10) };
}

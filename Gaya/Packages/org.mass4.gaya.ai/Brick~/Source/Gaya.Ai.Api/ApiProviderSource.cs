namespace Gaya.Ai.Api;

/// <summary>The model APIs the user added.</summary>
sealed class ApiProviderSource : IAgentProviderSource, IDisposable
{
    readonly AiSettings settings;
    readonly IEditorSettings stored;
    readonly ApiHost host;
    Dictionary<string, ApiProvider> made = [];
    string seen = "";

    public ApiProviderSource(AiSettings settings, IEditorSettings stored, ApiHost? host = null)
    {
        (this.settings, this.stored, this.host) = (settings, stored, host ?? ApiHost.Default);
        Load();
        stored.Changed += Load;
    }

    public IReadOnlyList<IAgentProvider> Providers { get; private set; } = [];

    public event Action? Changed;

    public void Dispose() => stored.Changed -= Load;

    void Load()
    {
        var endpoints = Endpoint.From(settings);
        var now = JsonSerializer.Serialize(endpoints);
        if (now == seen)
        {
            return;
        }

        seen = now;
        var computer = host with
        {
            KeyVariables =
            [
                .. host.KeyVariables.Concat(endpoints.Select(static e => e.KeyVariable))
                    .Where(static v => v.Length > 0).Distinct(),
            ],
        };

        // An unchanged API keeps its provider, and with it the models already read.
        var keys = string.Join(' ', computer.KeyVariables);
        made = endpoints.ToDictionary(e => $"{keys}\n{JsonSerializer.Serialize(e)}", static e => e).ToDictionary(
            static pair => pair.Key,
            pair => made.GetValueOrDefault(pair.Key) ?? new ApiProvider(pair.Value, computer));
        Providers = [.. made.Values];
        Changed?.Invoke();
    }
}

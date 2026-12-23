namespace Gaya.Ai;

/// <summary>An ACP agent the user added.</summary>
/// <param name="Name">What the user sees.</param>
/// <param name="Command">The command line that makes the program speak the protocol.</param>
public sealed record CustomAgent(string Name, string Command)
{
    /// <summary>The id of the provider made from it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Id => $"acp:{Name}";
}

/// <summary>
/// What the user chose about providers and models. Hidden, so that it is only the user's and no project can
/// redirect a program or a key; <see cref="ProvidersEditor"/> edits it.
/// </summary>
[EditorSetting("AI", Id = PageId, Hidden = true)]
public sealed class AiSettings
{
    /// <summary>The stable id of the page.</summary>
    public const string PageId = "gaya.ai";

    /// <summary>Favorite models, as <c>provider/model</c>.</summary>
    public List<string> FavoriteModels { get; set; } = [];

    /// <summary>Favorite agents' ids.</summary>
    public List<string> FavoriteProviders { get; set; } = [];

    /// <summary>The agent of the last conversation.</summary>
    public string LastProvider { get; set; } = "";

    /// <summary>The model, effort and mode last used with each agent.</summary>
    public Dictionary<string, AgentChoices> Choices { get; set; } = [];

    /// <summary>Agents the user turned off.</summary>
    public List<string> DisabledProviders { get; set; } = [];

    /// <summary>How providers are set up, by id; those left as they are have no entry.</summary>
    public Dictionary<string, AgentOptions> Agents { get; set; } = [];

    /// <summary>The model APIs the user added.</summary>
    public List<ApiEndpoint> Endpoints { get; set; } = [];

    /// <summary>The ACP agents the user added.</summary>
    public List<CustomAgent> CustomAgents { get; set; } = [];

    /// <summary>
    /// The name of the mode new conversations start in, for agents that have one called so; empty for the agent's own.
    /// </summary>
    public string DefaultMode { get; set; } = "";

    /// <summary>The preferred mode among the ones an agent has, or null.</summary>
    /// <param name="catalog">What the agent offers, or null when unknown.</param>
    public AgentMode? StartingMode(AgentCatalog? catalog) => catalog?.Modes.FirstOrDefault(m =>
        m.Name.Equals(DefaultMode, StringComparison.OrdinalIgnoreCase));

    /// <summary>How a provider is set up.</summary>
    /// <param name="providerId">The provider.</param>
    public AgentOptions OptionsFor(string providerId) => Agents.GetValueOrDefault(providerId) ?? new();

    /// <summary>Changes how a provider is set up.</summary>
    /// <param name="providerId">The provider.</param>
    /// <param name="change">Makes the new options from the old ones.</param>
    public void Change(string providerId, Func<AgentOptions, AgentOptions> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Agents[providerId] = change(OptionsFor(providerId));
    }

    /// <summary>Forgets a provider the user added, with its options and favorites.</summary>
    /// <param name="providerId">The provider.</param>
    public void Remove(string providerId)
    {
        CustomAgents.RemoveAll(a => a.Id == providerId);
        Endpoints.RemoveAll(e => e.Id == providerId);
        Agents.Remove(providerId);
        DisabledProviders.Remove(providerId);
        FavoriteProviders.Remove(providerId);
        FavoriteModels.RemoveAll(key => key.StartsWith(Key(providerId, string.Empty), StringComparison.Ordinal));
        Choices.Remove(providerId);
    }

    /// <summary>Moves a favorite model up or down among the favorites.</summary>
    /// <param name="index">Its position in <see cref="FavoriteModels"/>.</param>
    /// <param name="step">How far, negative for up.</param>
    public void MoveFavorite(int index, int step)
    {
        var to = Math.Clamp(index + step, 0, FavoriteModels.Count - 1);
        var key = FavoriteModels[index];
        FavoriteModels.RemoveAt(index);
        FavoriteModels.Insert(to, key);
    }

    /// <summary>Whether an agent is offered.</summary>
    /// <param name="providerId">The agent.</param>
    public bool IsEnabled(string providerId) => !DisabledProviders.Contains(providerId);

    /// <summary>Turns an agent on or off.</summary>
    /// <param name="providerId">The agent.</param>
    /// <param name="enabled">Whether to offer it.</param>
    public void SetEnabled(string providerId, bool enabled)
    {
        DisabledProviders.Remove(providerId);
        if (!enabled)
        {
            DisabledProviders.Add(providerId);
        }
    }

    /// <summary>Whether an agent is a favorite.</summary>
    /// <param name="providerId">The agent.</param>
    public bool IsFavoriteProvider(string providerId) => FavoriteProviders.Contains(providerId);

    /// <summary>Adds an agent to the favorites or removes it.</summary>
    /// <param name="providerId">The agent.</param>
    public void ToggleFavoriteProvider(string providerId) => Toggle(FavoriteProviders, providerId);

    /// <summary>Whether a model is a favorite.</summary>
    /// <param name="providerId">The agent.</param>
    /// <param name="modelId">The model.</param>
    public bool IsFavoriteModel(string providerId, string modelId) => FavoriteModels.Contains(Key(providerId, modelId));

    /// <summary>Adds a model to the favorites or removes it.</summary>
    /// <param name="providerId">The agent.</param>
    /// <param name="modelId">The model.</param>
    public void ToggleFavoriteModel(string providerId, string modelId) =>
        Toggle(FavoriteModels, Key(providerId, modelId));

    /// <summary>Puts favorites first and keeps the order otherwise.</summary>
    /// <typeparam name="T">What is listed.</typeparam>
    /// <param name="items">The list.</param>
    /// <param name="providerId">Reads an item's agent id.</param>
    public IEnumerable<T> FavoriteProvidersFirst<T>(IEnumerable<T> items, Func<T, string> providerId) =>
        items.OrderByDescending(item => IsFavoriteProvider(providerId(item)));

    internal static string Key(string providerId, string modelId) => $"{providerId}/{modelId}";

    static void Toggle(List<string> list, string value)
    {
        if (!list.Remove(value))
        {
            list.Add(value);
        }
    }
}

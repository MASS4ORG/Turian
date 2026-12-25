namespace Gaya.Ai;

/// <summary>What is known about an agent; filled by <see cref="ChatService.Refresh"/>.</summary>
public sealed class ProviderState
{
    internal ProviderState(IAgentProvider provider) => Provider = provider;

    /// <summary>The agent.</summary>
    public IAgentProvider Provider { get; }

    /// <summary>Whether it can be used, or null before the first look.</summary>
    public AgentStatus? Status { get; internal set; }

    /// <summary>Its models and modes, or null when not read.</summary>
    public AgentCatalog? Catalog { get; internal set; }

    /// <summary>How much of the plan is used, or null when unknown.</summary>
    public AgentQuota? Quota { get; internal set; }

    /// <summary>Whether a look is running.</summary>
    public bool Refreshing { get; internal set; }

    /// <summary>Why the agent's own conversations could not be listed, or null.</summary>
    public string? HistoryError { get; internal set; }

    /// <summary>Why the last look was incomplete, or null.</summary>
    public string? Error { get; internal set; }

    internal string? Folder { get; set; }

    internal DateTimeOffset RefreshedAt { get; set; }

    internal DateTimeOffset QuotaAskedAt { get; set; }
}

public sealed partial class ChatService
{
    static readonly TimeSpan RefreshLife = TimeSpan.FromMinutes(5);
    static readonly TimeSpan QuotaLife = TimeSpan.FromSeconds(60);

    readonly List<ProviderState> states = [];

    /// <summary>All agents, favorites first.</summary>
    public IReadOnlyList<ProviderState> Providers =>
        [.. settings.FavoriteProvidersFirst(states, static s => s.Provider.Id)];

    /// <summary>The state of one agent, or null when there is none with that id.</summary>
    /// <param name="providerId">The agent.</param>
    public ProviderState? Provider(string providerId) => states.Find(s => s.Provider.Id == providerId);

    /// <summary>Replaces the agents, such as after the user added one.</summary>
    /// <param name="providers">The agents.</param>
    public void SetProviders(IReadOnlyList<IAgentProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var next = providers.Select(p => states.Find(s => s.Provider == p) ?? new ProviderState(p)).ToList();
        states.Clear();
        states.AddRange(next);
    }

    /// <summary>Looks at an agent in the background: status, models and plan usage.</summary>
    /// <param name="providerId">The agent.</param>
    /// <param name="folder">The folder a conversation would work in.</param>
    /// <param name="force">Whether to look again although the last look is recent.</param>
    public void Refresh(string providerId, string folder, bool force = false)
    {
        var now = time.GetUtcNow();
        if (Provider(providerId) is not { Refreshing: false } state
            || (!force && state.Status is not null && state.Folder == folder && now - state.RefreshedAt < RefreshLife))
        {
            return;
        }

        state.Refreshing = true;
        state.Folder = folder;
        state.QuotaAskedAt = now;
        _ = Task.Run(() => LookAsync(state, folder));
    }

    async Task LookAsync(ProviderState state, string folder)
    {
        AgentStatus? status = null;
        AgentCatalog? catalog = null;
        AgentQuota? quota = null;
        string? error = null;
        try
        {
            status = await state.Provider.GetStatusAsync().ConfigureAwait(false);
            if (status.Availability == AgentAvailability.Ready)
            {
                catalog = await state.Provider.GetCatalogAsync(folder).ConfigureAwait(false);
                quota = await state.Provider.GetQuotaAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Whatever a provider throws is shown; a lost background task would leave the panel refreshing.
            error = ex.Message;
            if (ex is AgentException { SignInNeeded: true })
            {
                status = new(AgentAvailability.SignedOut, status?.Version, status?.Plan, ex.Message)
                {
                    SignIn = status?.SignIn,
                    InstallUrl = status?.InstallUrl,
                };
            }
        }

        Post(() =>
        {
            state.Status = status ?? new(AgentAvailability.Failed, Message: error);
            state.Catalog = catalog ?? state.Catalog;
            state.Quota = quota ?? state.Quota;
            state.Error = error;
            state.Refreshing = false;
            state.RefreshedAt = time.GetUtcNow();
        });
        if (status?.Availability is AgentAvailability.Ready or AgentAvailability.SignedOut)
        {
            await ListHistoryAsync(state, folder).ConfigureAwait(false);
        }
    }

    void RefreshQuota(ProviderState state)
    {
        var now = time.GetUtcNow();
        if (now - state.QuotaAskedAt < QuotaLife)
        {
            return;
        }

        state.QuotaAskedAt = now;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await state.Provider.GetQuotaAsync().ConfigureAwait(false) is { } quota)
                {
                    Post(() => state.Quota = quota);
                }
            }
            catch (AgentException)
            {
                // The last report stays.
            }
        });
    }

    static AgentQuota Merge(AgentQuota? known, AgentQuota news)
    {
        var windows = known?.Windows.ToList() ?? [];
        foreach (var window in news.Windows)
        {
            var index = windows.FindIndex(w => w.Name == window.Name);
            if (index < 0)
            {
                windows.Add(window);
            }
            else
            {
                windows[index] = window;
            }
        }

        return new(windows, news.ReadAt);
    }
}

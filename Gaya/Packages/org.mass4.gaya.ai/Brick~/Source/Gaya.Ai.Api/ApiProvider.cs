namespace Gaya.Ai.Api;

/// <summary>A model API offered as an agent.</summary>
sealed class ApiProvider(Endpoint endpoint, ApiHost host) : IAgentProvider
{
    static readonly AgentMode[] Modes =
    [
        new("plan", "Plan", "Only reads and searches."),
        new(ApiTools.Ask, "Ask", "Asks before every change and command."),
        new("edit", "Edit", "Changes files in the folder without asking; commands ask."),
    ];

    readonly Lock gate = new();
    Task<IReadOnlyList<ModelFacts>>? models;

    public Endpoint Endpoint => endpoint;

    public string Id => endpoint.Id;

    public string Name => endpoint.Name;

    public string Icon => endpoint.Icon;

    public AgentKind Kind => AgentKind.Api;

    public Task<AgentStatus> GetStatusAsync(CancellationToken cancellation = default)
    {
        var status = endpoint.Problem(host.Environment) is { } problem
            ? new AgentStatus(AgentAvailability.NotInstalled, Message: problem) { InstallUrl = endpoint.KeyPage }
            : new AgentStatus(AgentAvailability.Ready);
        return Task.FromResult(status);
    }

    public async Task<AgentCatalog> GetCatalogAsync(string workingDirectory, CancellationToken cancellation = default)
    {
        var listed = await ModelsAsync(cancellation).ConfigureAwait(false);
        return new AgentCatalog(
            [
                .. listed.Select(static (m, i) =>
                    new AgentModel(m.Id, m.Name) { Efforts = m.Efforts, IsDefault = i == 0 }),
            ],
            Modes, ApiTools.Ask);
    }

    public Task<AgentQuota?> GetQuotaAsync(CancellationToken cancellation = default) =>
        Task.FromResult<AgentQuota?>(null);

    public Task<IAgentSession> StartAsync(string workingDirectory, string? sessionId, AgentChoices choices,
        CancellationToken cancellation = default)
    {
        Check();
        var store = new ApiHistory(host.HistoryFolder);
        var record = sessionId is null ? new SessionRecord { Provider = Id } : Stored(store, sessionId);
        record.Apply(choices);
        var session = new ApiSession(this, host, store, sessionId ?? Guid.NewGuid().ToString("N"),
            Path.GetFullPath(workingDirectory), record);
        if (sessionId is null)
        {
            session.Announce();
        }

        return Task.FromResult<IAgentSession>(session);
    }

    SessionRecord Stored(ApiHistory store, string sessionId) =>
        store.Load(sessionId) is { } known && known.Provider == Id
            ? known
            : throw new AgentException("This conversation is no longer stored.") { SessionUnknown = true };

    public void Check()
    {
        if (endpoint.Problem(host.Environment) is { } problem)
        {
            throw new AgentException(problem);
        }
    }

    /// <summary>The facts about the chosen model, or the first listed when none is chosen.</summary>
    public async Task<ModelFacts> ModelAsync(string? chosen, CancellationToken cancellation)
    {
        IReadOnlyList<ModelFacts> listed;
        try
        {
            listed = await ModelsAsync(cancellation).ConfigureAwait(false);
        }
        catch (AgentException ex) when (chosen is not null && !ex.SignInNeeded)
        {
            // A server without a model list still answers for a named model.
            listed = [];
        }

        return chosen is null
            ? listed.Count > 0 ? listed[0] : throw new AgentException($"{Name} offers no model.")
            : listed.FirstOrDefault(m => m.Id == chosen) ?? new ModelFacts(chosen, chosen);
    }

    async Task<IReadOnlyList<ModelFacts>> ModelsAsync(CancellationToken cancellation)
    {
        Check();
        Task<IReadOnlyList<ModelFacts>> task;
        lock (gate)
        {
            if (models is null or { IsFaulted: true } or { IsCanceled: true })
            {
                models = ApiModels.ListAsync(endpoint, host, CancellationToken.None);
            }

            task = models;
        }

        try
        {
            return await task.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw ApiErrors.Explain(ex, endpoint, endpoint.Key(host.Environment));
        }
    }
}

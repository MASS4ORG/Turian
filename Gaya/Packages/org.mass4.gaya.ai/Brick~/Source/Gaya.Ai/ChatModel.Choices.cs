namespace Gaya.Ai;

public sealed partial class ChatModel
{
    string? newProvider;
    AgentChoices? newChoices;

    /// <summary>The agents the user did not turn off, favorites first; none while AI is off.</summary>
    public IReadOnlyList<ProviderState> Agents =>
        Off ? [] : [.. Service.Providers.Where(p => Settings.IsEnabled(p.Provider.Id))];

    /// <summary>An agent's models and the ones the user added to it.</summary>
    /// <param name="agent">The agent.</param>
    // shortcut: an added model has no reasoning levels, let the user name them once someone needs it.
    public IReadOnlyList<AgentModel> ModelsOf(ProviderState agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var listed = agent.Catalog?.Models ?? [];
        return
        [
            .. listed.Concat(Settings.OptionsFor(agent.Provider.Id).CustomModels
                .Select(static id => new AgentModel(id, id))).DistinctBy(static m => m.Id),
        ];
    }

    /// <summary>The models of an agent the user did not hide.</summary>
    /// <param name="agent">The agent.</param>
    public IEnumerable<AgentModel> Offered(ProviderState agent)
    {
        var models = ModelsOf(agent);
        var hidden = Settings.OptionsFor(agent.Provider.Id).HiddenModels;
        return hidden.Count == 0 ? models : models.Where(m => !hidden.Contains(m.Id));
    }

    /// <summary>The agent of the shown conversation, or of the next one; null when every agent is off.</summary>
    public string? ProviderId
    {
        get
        {
            if (Current is { } thread)
            {
                return thread.ProviderId;
            }

            var agents = Agents;
            var wanted = agents.FirstOrDefault(p => p.Provider.Id == (newProvider ?? Settings.LastProvider))
                ?? agents.FirstOrDefault(static p => p.Status?.Availability == AgentAvailability.Ready)
                ?? agents.FirstOrDefault();
            return wanted?.Provider.Id;
        }
    }

    /// <summary>The state of the agent in <see cref="ProviderId"/>, or null.</summary>
    public ProviderState? Agent => ProviderId is { } id ? Service.Provider(id) : null;

    /// <summary>The model, effort and mode in force.</summary>
    public AgentChoices Choices => Current?.Choices
        ?? newChoices
        ?? (ProviderId is { } id ? Settings.Choices.GetValueOrDefault(id) : null)
        ?? new();

    /// <summary>The chosen model, or the agent's default; null before the catalog is known.</summary>
    public AgentModel? Model
    {
        get
        {
            var models = Agent is { } agent ? ModelsOf(agent) : [];
            return Choices.Model is { } id
                ? models.FirstOrDefault(m => m.Id == id)
                : models.FirstOrDefault(static m => m.IsDefault) ?? (models.Count > 0 ? models[0] : null);
        }
    }

    /// <summary>The reasoning effort in force; null when the model has none or the agent decides.</summary>
    public string? Effort => Model is { Efforts.Count: > 0 } model ? Choices.Effort ?? model.DefaultEffort : null;

    /// <summary>The chosen mode, or the one a conversation starts in; null when the agent has none.</summary>
    public AgentMode? Mode
    {
        get
        {
            if (Agent?.Catalog is not { Modes.Count: > 0 } catalog)
            {
                return null;
            }

            var wanted = Choices.Mode ?? StartingMode(catalog);
            return catalog.Modes.FirstOrDefault(m => m.Id == wanted) ?? catalog.Modes[0];
        }
    }

    // The preferred mode where a new chat's agent has it, else the agent's own.
    string? StartingMode(AgentCatalog catalog) =>
        (Current is null ? Settings.StartingMode(catalog)?.Id : null) ?? catalog.DefaultMode;

    /// <summary>
    /// Takes a model. A conversation that has messages stays with its agent, so another agent's model starts a new one.
    /// </summary>
    /// <param name="providerId">The agent.</param>
    /// <param name="model">The model, or null to leave the choice to the agent.</param>
    public void SelectModel(string providerId, AgentModel? model)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (Current is { } thread && thread.ProviderId != providerId)
        {
            NewChatWithDraft();
        }

        if (Current is null)
        {
            newProvider = providerId;
            newChoices = Settings.Choices.GetValueOrDefault(providerId) ?? new();
            Settings.LastProvider = providerId;
        }

        if (model is not null)
        {
            var effort = EffortFor(model);
            Apply(new(model.Id, effort), clearEffort: effort is null);
        }
        else
        {
            SaveSettings();
        }

        FocusComposer = true;
    }

    // The message being written moves along to the new chat.
    void NewChatWithDraft()
    {
        var draft = Draft;
        var (text, files) = (draft.Text, draft.Files.ToList());
        draft.Text = string.Empty;
        draft.Files.Clear();
        NewChat();
        Draft.Text = text;
        Draft.Files.Clear();
        Draft.Files.AddRange(files);
    }

    // The chosen effort where the model has it, else its default or a middle one.
    string? EffortFor(AgentModel model) =>
        Choices.Effort is { } chosen && model.Efforts.Contains(chosen)
            ? chosen
            : model.DefaultEffort ?? (model.Efforts.Count > 0 ? model.Efforts[model.Efforts.Count / 2] : null);

    /// <summary>Takes a reasoning effort of the current model.</summary>
    /// <param name="effort">The effort.</param>
    public void SetEffort(string effort) => Apply(new(Effort: effort));

    /// <summary>Takes a mode of the current agent.</summary>
    /// <param name="mode">The mode's id.</param>
    public void SetMode(string mode) => Apply(new(Mode: mode));

    void Apply(AgentChoices change, bool clearEffort = false)
    {
        if (Current is { } thread)
        {
            Service.Configure(thread, change);
            return;
        }

        if (ProviderId is not { } provider)
        {
            return;
        }

        var old = Choices;
        newChoices = new(change.Model ?? old.Model, clearEffort ? null : change.Effort ?? old.Effort,
            change.Mode ?? old.Mode);
        newProvider = provider;
        Settings.Choices[provider] = newChoices;
        Settings.LastProvider = provider;
        SaveSettings();
    }

    /// <summary>Adds a model to the favorites or removes it.</summary>
    /// <param name="providerId">The agent.</param>
    /// <param name="modelId">The model.</param>
    public void ToggleFavoriteModel(string providerId, string modelId)
    {
        Settings.ToggleFavoriteModel(providerId, modelId);
        SaveSettings();
    }

    /// <summary>Adds an agent to the favorites or removes it.</summary>
    /// <param name="providerId">The agent.</param>
    public void ToggleFavoriteProvider(string providerId)
    {
        Settings.ToggleFavoriteProvider(providerId);
        SaveSettings();
    }

    /// <summary>Looks at every offered agent again, or only when the last look is old.</summary>
    /// <param name="force">Whether to look although the last look is recent.</param>
    public void Refresh(bool force)
    {
        foreach (var agent in Agents)
        {
            Service.Refresh(agent.Provider.Id, Folder, force);
        }
    }

    /// <summary>
    /// Looks again when the panel is shown or focused: at once at agents that could not be used, since the user may
    /// have signed in or installed them, and at the others only when the last look is old.
    /// </summary>
    public void RefreshOnReturn()
    {
        foreach (var agent in Agents)
        {
            var unready = agent.Status is { } status && status.Availability != AgentAvailability.Ready;
            Service.Refresh(agent.Provider.Id, Folder, unready);
        }
    }

    /// <summary>Runs the agent's sign-in in a terminal, or copies the command when the host has none.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="copy">Puts text on the clipboard.</param>
    public void SignIn(ProviderState agent, Action<string> copy)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(copy);
        if (agent.Status?.SignIn is { } launch)
        {
            RunAccount(agent, launch, copy);
        }
    }

    /// <summary>Runs the agent's sign-out in a terminal, or copies the command when the host has none.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="copy">Puts text on the clipboard.</param>
    public void SignOut(ProviderState agent, Action<string> copy)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(copy);
        if (agent.Status?.SignOut is { } launch)
        {
            RunAccount(agent, launch, copy);
        }
    }

    // With the agent's own variables, so that it signs in where the chat will look.
    void RunAccount(ProviderState agent, ProcessLaunch launch, Action<string> copy)
    {
        launch = launch with { Environment = Settings.OptionsFor(agent.Provider.Id).Variables(agent.Provider.Id) };
        if (services.GetService<ITerminals>() is { } terminals)
        {
            terminals.Open(launch, agent.Provider.Name);
        }
        else
        {
            copy(string.Join(' ', launch.Arguments.Prepend(launch.FileName)));
            Notify(T(L("The command was copied. Run it in a terminal.")));
        }
    }
}

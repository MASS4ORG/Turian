namespace Gaya.Ai;

/// <summary>What the panel shows.</summary>
public enum ChatView
{
    /// <summary>The current conversation.</summary>
    Conversation,

    /// <summary>The list of conversations.</summary>
    Chats,

    /// <summary>Limits, tokens and cost.</summary>
    Usage,
}

/// <summary>What the user typed and attached for one conversation and has not sent yet.</summary>
public sealed class ChatDraft
{
    /// <summary>The message.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>The attached files' absolute paths.</summary>
    public List<string> Files { get; } = [];
}

/// <summary>
/// The state behind the chat panel that outlives it: the shown conversation, drafts and the services the panel and the
/// commands act on. Used on the UI thread.
/// </summary>
public sealed partial class ChatModel : IDisposable
{
    readonly IServiceProvider services;
    readonly Dictionary<Guid, ChatDraft> drafts = [];
    readonly HashSet<(Guid, string)> announced = [];
    readonly IFocusTracker? focus;
    readonly IReadOnlyList<IAgentProviderSource> sources;
    readonly IEditorSettings? stored;
    string? project;
    bool rendered;
    bool rebuild;
    string? storageError;

    /// <summary>Creates the model; reads nothing from the agents until the panel is shown.</summary>
    /// <param name="service">The conversations.</param>
    /// <param name="settings">The user's choices.</param>
    /// <param name="services">The host services, asked when they are needed.</param>
    public ChatModel(ChatService service, AiSettings settings, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(services);
        (Service, Settings, this.services) = (service, settings, services);
        Preferences = services.GetService<AiPreferences>() ?? new();
        stored = services.GetService<IEditorSettings>();
        service.SettingsEdited += SaveSettings;
        focus = services.GetService<IFocusTracker>();
        if (focus is not null)
        {
            focus.Changed += OnFocus;
        }

        sources = [.. services.GetServices<IAgentProviderSource>()];
        foreach (var source in sources)
        {
            source.Changed += OnSourceChanged;
        }
    }

    /// <summary>The conversations and agents.</summary>
    public ChatService Service { get; }

    /// <summary>The user's choices.</summary>
    public AiSettings Settings { get; }

    /// <summary>How the chat behaves in the open project.</summary>
    public AiPreferences Preferences { get; }

    /// <summary>Whether AI is turned off; read once per frame, so that both passes draw the same.</summary>
    public bool Off { get; private set; }

    /// <summary>The shown conversation, or null for one that starts with the next message.</summary>
    public ChatThread? Current { get; private set; }

    /// <summary>What the panel shows.</summary>
    public ChatView View { get; set; }

    /// <summary>Set when the composer should take the keyboard; the panel clears it.</summary>
    public bool FocusComposer { get; set; }

    /// <summary>Set when the agents should be looked at again; the panel clears it.</summary>
    public bool RefreshRequested { get; set; } = true;

    /// <summary>The draft of the shown conversation.</summary>
    public ChatDraft Draft
    {
        get
        {
            var key = Current?.Id ?? Guid.Empty;
            if (!drafts.TryGetValue(key, out var draft))
            {
                drafts[key] = draft = new();
            }

            return draft;
        }
    }

    /// <summary>The folder of the shown conversation, or the one a new one would work in.</summary>
    public string Folder => Current?.WorkingDirectory
        ?? services.GetService<IWorkspaceContext>()?.RootPath
        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The open folder, or null when none is open.</summary>
    public string? Workspace => services.GetService<IWorkspaceContext>()?.RootPath;

    /// <summary>Translates a UI string.</summary>
    /// <param name="source">The English text.</param>
    public string T(string source) => services.GetService<IShellLocalization>()?.T(source) ?? source;

    /// <summary>Shows a toast; does nothing without a notification service.</summary>
    /// <param name="message">The message.</param>
    /// <param name="kind">What it is about.</param>
    public void Notify(string message, StatusKind kind = StatusKind.Info) =>
        services.GetService<INotifications>()?.Show(message, kind);

    /// <summary>Shows a conversation.</summary>
    /// <param name="thread">The conversation.</param>
    public void Open(ChatThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Service.Show(thread);
        (Current, View, FocusComposer) = (thread, ChatView.Conversation, true);
    }

    /// <summary>Starts an empty conversation; it is kept once the first message is sent.</summary>
    public void NewChat()
    {
        Service.Show(null);
        (Current, View, FocusComposer) = (null, ChatView.Conversation, true);
    }

    /// <summary>Removes a conversation; the panel moves to a new one when it showed it.</summary>
    /// <param name="thread">The conversation.</param>
    public void Delete(ChatThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Service.Delete(thread);
        drafts.Remove(thread.Id);
        if (Current == thread)
        {
            var view = View;
            NewChat();
            View = view;
        }
    }

    /// <summary>Sends the draft; nothing happens when it is empty or no agent can be used.</summary>
    public void Send()
    {
        var draft = Draft;
        var text = draft.Text.Trim();
        if (Off || (text.Length == 0 && draft.Files.Count == 0))
        {
            return;
        }

        if (Current is null)
        {
            if (ProviderId is not { } provider)
            {
                return;
            }

            var thread = Service.Create(provider, Folder, Choices);
            drafts.Remove(Guid.Empty);
            drafts[thread.Id] = draft;
            Current = thread;
            Service.Show(thread);
        }

        Service.Send(Current, new AgentPrompt(text, [.. draft.Files]));
        draft.Text = string.Empty;
        draft.Files.Clear();
    }

    /// <summary>Stops the answer of the shown conversation.</summary>
    public void Stop()
    {
        if (Current is { } thread)
        {
            Service.Interrupt(thread);
        }
    }

    /// <summary>Puts the last message of the user back into the empty composer.</summary>
    public void Recall()
    {
        var last = Current?.Queued.Count > 0
            ? Current.Queued[^1].Text
            : Current?.Entries.OfType<UserEntry>().LastOrDefault()?.Text;
        if (Draft.Text.Length == 0 && last is not null)
        {
            Draft.Text = last;
        }
    }

    /// <summary>Attaches a file to the draft once.</summary>
    /// <param name="path">The absolute path.</param>
    public void Attach(string path)
    {
        if (!string.IsNullOrEmpty(path) && !Draft.Files.Contains(path, WorkspacePaths.Comparer))
        {
            Draft.Files.Add(path);
        }
    }

    /// <summary>Lists the files of a folder for completion, or null when nothing can.</summary>
    public IWorkspaceFiles? Files => services.GetService<IWorkspaceFiles>();

    /// <summary>The path of the file of the active document, or null.</summary>
    public string? ActiveFile => services.GetService<IDocumentService>()?.Active?.SourcePath;

    /// <summary>Attaches the file of the active document, or says that there is none.</summary>
    public void AttachActiveFile()
    {
        if (ActiveFile is { } path)
        {
            Attach(path);
            (View, FocusComposer) = (ChatView.Conversation, true);
        }
        else
        {
            Notify(T(L("No file is open.")), StatusKind.Warning);
        }
    }

    /// <summary>Asks for a file to attach, when the host has a file dialog.</summary>
    public void BrowseForFile() => services.GetService<IFileDialogService>()?.Show(new FileDialogRequest
    {
        Mode = FileDialogMode.OpenFile,
        Title = T(L("Attach file")),
        StartPath = Folder,
        OnComplete = path =>
        {
            if (path is not null)
            {
                Attach(path);
            }
        },
    });

    /// <summary>Writes the settings soon.</summary>
    public void SaveSettings() => stored?.NotifyChanged(AiSettings.PageId);

    /// <summary>Applies background work and tells about approvals nobody is looking at; once per frame.</summary>
    public void Tick()
    {
        if (rebuild)
        {
            rebuild = false;
            RebuildProviders();
        }

        ReadOff();
        FollowProject();
        if (!rendered)
        {
            Service.Show(null);
        }

        Service.Update();
        AnnounceApprovals();
        if (Service.StorageError is { } error && error != storageError)
        {
            Notify(error, StatusKind.Error);
        }

        storageError = Service.StorageError;
        rendered = false;
    }

    /// <summary>Told by the panel that it is drawn this frame.</summary>
    public void Rendered()
    {
        rendered = true;
        ReadOff();
        Service.Show(View == ChatView.Conversation ? Current : null);
    }

    // A project may turn AI off but not on again over the user's own choice.
    void ReadOff()
    {
        var off = Preferences.DisableAi || (stored is not null && stored.TryRead(AiPreferences.PageId,
            nameof(AiPreferences.DisableAi), SettingsScope.User, out var own) && own is true);
        if (off && !Off)
        {
            Service.StopAll();
        }

        RefreshRequested |= Off && !off;
        Off = off;
    }

    // The next message belongs to the open project, so a chat of the one before stays in the list only.
    void FollowProject()
    {
        var now = Workspace;
        if (WorkspacePaths.Comparer.Equals(project, now))
        {
            return;
        }

        project = now;
        if (Current is not null && !IsHere(Current))
        {
            var view = View;
            NewChat();
            (View, FocusComposer) = (view, false);
        }
    }

    /// <summary>Whether a conversation works in the open folder.</summary>
    /// <param name="thread">The conversation.</param>
    public bool IsHere(ChatThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        return WorkspacePaths.Comparer.Equals(thread.WorkingDirectory, Workspace);
    }

    void AnnounceApprovals()
    {
        foreach (var thread in Service.Active)
        {
            var visible = rendered && View == ChatView.Conversation && thread == Current;
            foreach (var approval in thread.Approvals)
            {
                if (announced.Add((thread.Id, approval.Id)) && !visible)
                {
                    Notify($"{T(L("An agent waits for your approval:"))} {TitleOf(thread)}", StatusKind.Warning);
                }
            }
        }
    }

    /// <summary>What a conversation is called in lists.</summary>
    /// <param name="thread">The conversation, or null for a new one.</param>
    public string TitleOf(ChatThread? thread) =>
        thread is { Title.Length: > 0 } ? thread.Title : T(L("New chat"));

    void OnFocus(string panelId)
    {
        // The user may have signed in or installed something meanwhile.
        if (panelId == ChatPanel.PanelId)
        {
            RefreshRequested = true;
        }
    }

    void OnSourceChanged() => rebuild = true;

    /// <summary>
    /// Takes the agents again from the settings and the plugins that add some. What is known about the others stays.
    /// </summary>
    /// <param name="changedId">The agent that was set up differently, or null.</param>
    public void RebuildProviders(string? changedId = null) => Service.SetProviders(
        Providers(AgentProviders.Create(Settings).Select(made => made.Id == changedId ? made
            : Service.Provider(made.Id)?.Provider ?? made), services));

    /// <summary>Makes an agent anew after its options changed, and looks at it.</summary>
    /// <param name="providerId">The agent.</param>
    public void Reconfigure(string providerId)
    {
        SaveSettings();
        RebuildProviders(providerId);
        if (Settings.IsEnabled(providerId) && !Off)
        {
            Service.Refresh(providerId, Folder, force: true);
        }
    }

    /// <summary>The built-in agents, the user's own and the ones other plugins add, each id once.</summary>
    /// <param name="settings">The user's choices.</param>
    /// <param name="services">Where the sources are registered.</param>
    public static IReadOnlyList<IAgentProvider> Providers(AiSettings settings, IServiceProvider services) =>
        Providers(AgentProviders.Create(settings), services);

    static IReadOnlyList<IAgentProvider> Providers(IEnumerable<IAgentProvider> own, IServiceProvider services) =>
    [
        .. own
            .Concat(services.GetServices<IAgentProviderSource>().SelectMany(static s => s.Providers))
            .DistinctBy(static p => p.Id),
    ];

    /// <inheritdoc />
    public void Dispose()
    {
        Service.SettingsEdited -= SaveSettings;
        if (focus is not null)
        {
            focus.Changed -= OnFocus;
        }

        foreach (var source in sources)
        {
            source.Changed -= OnSourceChanged;
        }

        Service.Dispose();
    }
}

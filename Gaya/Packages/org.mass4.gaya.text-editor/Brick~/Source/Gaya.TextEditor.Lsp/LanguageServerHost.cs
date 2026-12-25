namespace Gaya.TextEditor.Lsp;

/// <summary>The language servers of one workspace: it finds the definition that serves a file, starts one client per
/// definition on first use and shares it between documents, shuts a client down once no document uses it for a while,
/// and follows the catalog when definitions come and go.</summary>
public sealed class LanguageServerHost : IAsyncDisposable
{
    readonly ILanguageServerCatalog catalog;
    readonly IWorkspaceContext workspace;
    readonly ILogger logger;
    readonly IServerTransportFactory transports;
    readonly LanguageClientOptions options;
    readonly Lock gate = new();
    readonly Dictionary<string, ClientEntry> clients = new(StringComparer.Ordinal);
    Task settled = Task.CompletedTask;
    bool disposed;

    /// <summary>A host over a catalog and a workspace; <paramref name="transports"/> starts the servers.</summary>
    public LanguageServerHost(ILanguageServerCatalog catalog, IWorkspaceContext workspace, ILogger logger,
        IServerTransportFactory transports, LanguageClientOptions? options = null)
    {
        this.catalog = catalog;
        this.workspace = workspace;
        this.logger = logger;
        this.transports = transports;
        this.options = options ?? new LanguageClientOptions();
        catalog.Changed += OnCatalogChanged;
    }

    /// <summary>Raised on any thread when a server asks to show a message.</summary>
    public event Action<ShowMessageParams>? MessageShown;

    /// <summary>Raised on any thread for each step of the work a server reports.</summary>
    public event Action<ServerProgress>? ProgressReported;

    /// <summary>How long a client without documents is kept before it is shut down.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Answers a server's <c>window/showMessageRequest</c> with the chosen action, or null for none.</summary>
    public Func<ShowMessageRequestParams, CancellationToken, Task<MessageActionItem?>>? ShowMessageRequestHandler
    {
        get;
        set;
    }

    /// <summary>Answers a server's <c>workspace/applyEdit</c>; without it every edit is reported as not
    /// applied.</summary>
    public Func<ApplyWorkspaceEditParams, CancellationToken, Task<ApplyWorkspaceEditResult>>? ApplyEditHandler
    {
        get;
        set;
    }

    /// <summary>Where the places that go-to requests find end up; documents attached while it is null ignore those
    /// requests.</summary>
    public NavigationTargets? Navigation { get; set; }

    /// <summary>Applies the workspace edits of rename and code actions, and of a server's <c>workspace/applyEdit</c>
    /// when <see cref="ApplyEditHandler"/> is not set; documents attached while it is null offer neither rename nor
    /// code actions.</summary>
    public IWorkspaceEditApplier? EditApplier { get; set; }

    /// <summary>The clients that run now, keyed by definition id.</summary>
    public IReadOnlyDictionary<string, LanguageClient> Clients
    {
        get
        {
            lock (gate)
            {
                return clients.ToDictionary(static entry => entry.Key, static entry => entry.Value.Client);
            }
        }
    }

    /// <summary>Binds an editor to the server that serves its file and returns at once: the server starts in the
    /// background and the document queues its work until it is ready, or stays idle when the server is
    /// unavailable.</summary>
    /// <param name="state">The editor state to mirror.</param>
    /// <param name="path">The absolute path of the file.</param>
    /// <param name="languageId">The language identifier the server is told.</param>
    /// <param name="notice">Tells the user why a rename or code action failed, on the UI thread.</param>
    /// <returns>The document, or null when no definition serves the file or the file is already attached.</returns>
    public LspDocument? Attach(TextEditorState state, string path, string languageId, Action<string>? notice = null)
    {
        if (catalog.ForExtension(Path.GetExtension(path)) is not { } definition)
        {
            return null;
        }
        var client = ClientFor(definition);
        if (client is null)
        {
            return null;
        }
        var document = LspDocument.Attach(state, path, languageId, client, logger, Navigation, Watching(EditApplier),
            notice);
        if (document is null)
        {
            logger.LogWarning("{Path} is already attached to {Server}", path, definition.DisplayName);
        }
        return document;
    }

    /// <summary>Shuts every client down and stops following the catalog.</summary>
    public async ValueTask DisposeAsync()
    {
        List<ClientEntry> entries;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            entries = [.. clients.Values];
            clients.Clear();
        }
        catalog.Changed -= OnCatalogChanged;
        await Task.WhenAll(entries.Select(ShutDownAsync)).ConfigureAwait(false);
    }

    LanguageClient? ClientFor(LanguageServerDefinition definition)
    {
        lock (gate)
        {
            if (disposed)
            {
                return null;
            }
            if (clients.TryGetValue(definition.Id, out var existing))
            {
                existing.CancelIdle();
                return existing.Client;
            }
        }
        return Start(definition);
    }

    LanguageClient? Start(LanguageServerDefinition definition)
    {
        var client = new LanguageClient(definition, workspace, logger, transports, options);
        var entry = new ClientEntry(definition, client);
        client.MessageShown += message => MessageShown?.Invoke(message);
        client.ProgressReported += progress => ProgressReported?.Invoke(progress);
        client.ShowMessageRequestHandler = (request, cancellation) =>
            ShowMessageRequestHandler?.Invoke(request, cancellation) ?? Task.FromResult<MessageActionItem?>(null);
        client.ApplyEditHandler = ApplyServerEditAsync;
        client.BecameEmpty += () => ArmIdleShutdown(entry);
        lock (gate)
        {
            if (disposed)
            {
                return null;
            }
            if (clients.TryGetValue(definition.Id, out var raced))
            {
                return raced.Client;
            }
            clients[definition.Id] = entry;
        }
        client.Start();
        return client;
    }

    Task<ApplyWorkspaceEditResult> ApplyServerEditAsync(
        ApplyWorkspaceEditParams request, CancellationToken cancellation)
    {
        if (ApplyEditHandler is { } handler)
        {
            return handler(request, cancellation);
        }

        return Watching(EditApplier) is { } applier
            ? WorkspaceEditMapper.AnswerAsync(applier, request, cancellation)
            : Task.FromResult(new ApplyWorkspaceEditResult(false, "The editor does not apply server edits"));
    }

    /// <summary>The applier, followed by a <c>workspace/didChangeWatchedFiles</c> notification of the closed files an
    /// applied edit wrote to every server that watches them.</summary>
    IWorkspaceEditApplier? Watching(IWorkspaceEditApplier? applier) =>
        applier is null ? null : new WatchedFilesApplier(applier, NotifyFilesWritten);

    void NotifyFilesWritten(IReadOnlyList<WrittenFile> files)
    {
        List<LanguageClient> running;
        lock (gate)
        {
            running = [.. clients.Values.Select(static entry => entry.Client)];
        }
        _ = Task.WhenAll(running.Select(client => client.NotifyWatchedFilesAsync(files)));
    }

    void ArmIdleShutdown(ClientEntry entry)
    {
        var idle = entry.ArmIdle();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(IdleTimeout, idle).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            lock (gate)
            {
                if (entry.Client.DocumentCount > 0 || !clients.TryGetValue(entry.Definition.Id, out var current)
                    || !ReferenceEquals(current, entry))
                {
                    return;
                }
                clients.Remove(entry.Definition.Id);
            }
            logger.LogInformation("Shutting down the idle language server {Server}", entry.Definition.DisplayName);
            await ShutDownAsync(entry).ConfigureAwait(false);
        });
    }

    /// <summary>Completes once the reconciliation of every catalog change so far is over.</summary>
    internal Task Settled
    {
        get
        {
            lock (gate)
            {
                return settled;
            }
        }
    }

    void OnCatalogChanged()
    {
        lock (gate)
        {
            settled = ReconcileAfterAsync(settled);
        }
    }

    async Task ReconcileAfterAsync(Task previous)
    {
        await previous.ConfigureAwait(false);
        try
        {
            await ReconcileAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            logger.LogError(error, "Following the language server catalog failed");
        }
    }

    /// <summary>Shuts down the clients whose definition left the catalog and restarts those whose definition was
    /// replaced, moving their documents to the new client.</summary>
    async Task ReconcileAsync()
    {
        await Task.Yield();
        var changed = new List<(ClientEntry Entry, LanguageServerDefinition? Replacement)>();
        lock (gate)
        {
            foreach (var entry in clients.Values)
            {
                var replacement = catalog.All.FirstOrDefault(definition => definition.Id == entry.Definition.Id);
                if (!ReferenceEquals(replacement, entry.Definition))
                {
                    changed.Add((entry, replacement));
                }
            }
            foreach (var (entry, _) in changed)
            {
                clients.Remove(entry.Definition.Id);
            }
        }
        foreach (var (entry, replacement) in changed)
        {
            var documents = entry.Client.TakeDocuments();
            await ShutDownAsync(entry).ConfigureAwait(false);
            var client = replacement is null ? null : Start(replacement);
            foreach (var document in documents)
            {
                document.Rebind(client);
            }
        }
    }

    async Task ShutDownAsync(ClientEntry entry)
    {
        entry.CancelIdle();
        try
        {
            await entry.Client.ShutdownAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            logger.LogError(error, "Shutting down {Server} failed", entry.Definition.DisplayName);
        }
    }

    sealed class ClientEntry(LanguageServerDefinition definition, LanguageClient client)
    {
        CancellationTokenSource? idle;

        public LanguageServerDefinition Definition { get; } = definition;

        public LanguageClient Client { get; } = client;

        public CancellationToken ArmIdle()
        {
            var next = new CancellationTokenSource();
            Interlocked.Exchange(ref idle, next)?.Cancel();
            return next.Token;
        }

        public void CancelIdle() => Interlocked.Exchange(ref idle, null)?.Cancel();
    }
}

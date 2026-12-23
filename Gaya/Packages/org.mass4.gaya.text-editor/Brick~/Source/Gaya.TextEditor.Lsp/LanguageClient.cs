namespace Gaya.TextEditor.Lsp;

/// <summary>The client of one language server definition in one workspace: it launches the server, runs the handshake,
/// restarts it with a growing wait when it crashes, answers what the server asks of the client, and shuts it down. The
/// documents attached to it are opened again after every restart. Everything here runs on any thread.</summary>
public sealed partial class LanguageClient : ILanguageServerConnection, IAsyncDisposable
{
    readonly LanguageServerDefinition definition;
    readonly IWorkspaceContext workspace;
    readonly ILogger logger;
    readonly IServerTransportFactory transports;
    readonly LanguageClientOptions options;
    readonly LanguageServerContext context;
    readonly CancellationTokenSource stopping = new();
    readonly TaskCompletionSource shutdownDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Lock gate = new();
    readonly Dictionary<string, LspDocument> documents = new(StringComparer.Ordinal);
    readonly List<(int Number, TaskCompletionSource<bool> Waiter)> waiters = [];
    LspSession? current;
    LspSession? ready;
    Task? supervisor;
    LanguageClientState state;
    int sessions;
    int stopped;

    /// <summary>A client for a definition in a workspace; call <see cref="Start"/> to launch the server.</summary>
    public LanguageClient(LanguageServerDefinition definition, IWorkspaceContext workspace, ILogger logger,
        IServerTransportFactory transports, LanguageClientOptions? options = null)
    {
        this.definition = definition;
        this.workspace = workspace;
        this.logger = logger;
        this.transports = transports;
        this.options = options ?? new LanguageClientOptions();
        context = new LanguageServerContext(workspace, logger);
        SubscribeBuiltIns();
    }

    /// <summary>Raised on any thread when <see cref="State"/> changes.</summary>
    public event Action<LanguageClientState>? StateChanged;

    /// <summary>The id of the definition this client runs.</summary>
    public string DefinitionId => definition.Id;

    /// <summary>Where the client is in its life.</summary>
    public LanguageClientState State
    {
        get
        {
            lock (gate)
            {
                return state;
            }
        }
    }

    /// <summary>What the running server supports and has registered, or null while none runs.</summary>
    public ServerFeatures? Features
    {
        get
        {
            lock (gate)
            {
                return ready?.Features;
            }
        }
    }

    /// <summary>How many documents are attached.</summary>
    public int DocumentCount
    {
        get
        {
            lock (gate)
            {
                return documents.Count;
            }
        }
    }

    /// <summary>Starts launching the server in the background; calling it again does nothing.</summary>
    public void Start()
    {
        lock (gate)
        {
            if (state != LanguageClientState.Created)
            {
                return;
            }
            state = LanguageClientState.Starting;
        }
        workspace.Changed += OnWorkspaceChanged;
        StateChanged?.Invoke(LanguageClientState.Starting);
        lock (gate)
        {
            supervisor = Task.Run(SuperviseAsync);
        }
    }

    /// <summary>Completes once the server has been initialized that many times (the first start is 1, the first restart
    /// 2), with true, or with false when the client reaches a final state without getting there.</summary>
    public Task<bool> WaitForSessionAsync(int number = 1, CancellationToken cancellation = default)
    {
        lock (gate)
        {
            if (sessions >= number)
            {
                return Task.FromResult(true);
            }
            if (IsFinal(state))
            {
                return Task.FromResult(false);
            }
            var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add((number, waiter));
            return waiter.Task.WaitAsync(cancellation);
        }
    }

    /// <summary>Stops the client: asks the server to shut down and exit, and kills it when it does not in
    /// time.</summary>
    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0)
        {
            await shutdownDone.Task.ConfigureAwait(false);
            return;
        }
        workspace.Changed -= OnWorkspaceChanged;
        await stopping.CancelAsync().ConfigureAwait(false);
        LspSession? session;
        lock (gate)
        {
            session = current;
            current = null;
        }
        if (supervisor is { } running)
        {
            try
            {
                await running.ConfigureAwait(false);
            }
            catch (Exception error)
            {
                logger.LogError(error, "The supervisor of the language server {Server} failed", definition.DisplayName);
            }
        }
        if (session is not null)
        {
            PublishLost(session);
            await StopServerAsync(session).ConfigureAwait(false);
        }
        SetState(LanguageClientState.Stopped);
        shutdownDone.TrySetResult();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await ShutdownAsync().ConfigureAwait(false);

    internal event Action? BecameEmpty;

    internal bool Attach(LspDocument document)
    {
        LspSession? running;
        lock (gate)
        {
            if (!documents.TryAdd(document.Uri, document))
            {
                return false;
            }
            running = ready;
        }
        if (running is not null)
        {
            document.OnSessionReady(running);
        }
        return true;
    }

    internal void Detach(LspDocument document)
    {
        bool empty;
        lock (gate)
        {
            if (!documents.TryGetValue(document.Uri, out var existing) || existing != document)
            {
                return;
            }
            documents.Remove(document.Uri);
            empty = documents.Count == 0;
        }
        if (empty)
        {
            BecameEmpty?.Invoke();
        }
    }

    internal List<LspDocument> TakeDocuments()
    {
        lock (gate)
        {
            var taken = new List<LspDocument>(documents.Values);
            documents.Clear();
            return taken;
        }
    }

    static bool IsFinal(LanguageClientState state) =>
        state is LanguageClientState.Unavailable or LanguageClientState.Failed or LanguageClientState.Stopped;

    async Task SuperviseAsync()
    {
        var crashes = new List<DateTimeOffset>();
        var token = stopping.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (await ResolveLaunchAsync(token).ConfigureAwait(false) is not { } launch)
                {
                    logger.LogWarning("The language server {Server} is unavailable", definition.DisplayName);
                    SetState(LanguageClientState.Unavailable);
                    return;
                }
                if (!await RunSessionAsync(launch, token).ConfigureAwait(false)
                    || !await AllowRestartAsync(crashes, token).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
        }
    }

    async Task<ProcessLaunch?> ResolveLaunchAsync(CancellationToken token)
    {
        try
        {
            return await definition.ResolveAsync(context, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "The language server {Server} could not be resolved", definition.DisplayName);
            return null;
        }
    }

    /// <summary>Starts one session and waits for it to end; false when the client was stopped meanwhile.</summary>
    async Task<bool> RunSessionAsync(ProcessLaunch launch, CancellationToken token)
    {
        LspSession? session = null;
        try
        {
            session = await StartSessionAsync(launch, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
        {
            logger.LogError(error, "The language server {Server} did not start", definition.DisplayName);
        }
        if (session is null)
        {
            return !token.IsCancellationRequested;
        }
        PublishReady(session);
        using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            await Task.WhenAny(session.Connection.Completion, Task.Delay(Timeout.Infinite, waiting.Token))
                .ConfigureAwait(false);
            await waiting.CancelAsync().ConfigureAwait(false);
        }
        if (token.IsCancellationRequested)
        {
            return false;
        }
        logger.LogWarning("The language server {Server} ended unexpectedly", definition.DisplayName);
        PublishLost(session);
        await session.DisposeAsync().ConfigureAwait(false);
        return true;
    }

    /// <summary>Counts a crash and waits out the backoff; false when the client gave up or was stopped
    /// meanwhile.</summary>
    async Task<bool> AllowRestartAsync(List<DateTimeOffset> crashes, CancellationToken token)
    {
        var now = options.Time.GetUtcNow();
        crashes.RemoveAll(at => now - at > options.CrashWindow);
        crashes.Add(now);
        if (crashes.Count >= options.MaxCrashes)
        {
            logger.LogError("The language server {Server} crashed {Count} times within {Window}; giving up",
                definition.DisplayName, crashes.Count, options.CrashWindow);
            SetState(LanguageClientState.Failed);
            return false;
        }
        var doublings = Math.Min(crashes.Count - 1, 20);
        var wait = TimeSpan.FromTicks(Math.Min(options.MaxBackoff.Ticks, options.InitialBackoff.Ticks << doublings));
        logger.LogInformation("Restarting the language server {Server} in {Wait}", definition.DisplayName, wait);
        SetState(LanguageClientState.Restarting);
        await Task.Delay(wait, options.Time, token).ConfigureAwait(false);
        SetState(LanguageClientState.Starting);
        return true;
    }

    async Task<LspSession> StartSessionAsync(ProcessLaunch launch, CancellationToken token)
    {
        var name = definition.DisplayName;
        var transport = await transports
            .StartAsync(launch, line => logger.LogDebug("[{Server} stderr] {Line}", name, line), token)
            .ConfigureAwait(false);
        var connection = new JsonRpcConnection(transport.Input, transport.Output, null,
            message => logger.LogDebug("[{Server}] {Message}", name, message));
        var session = new LspSession(transport, connection);
        RegisterHandlers(session);
        connection.Start();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(options.InitializeTimeout);
            var result = await connection
                .RequestAsync<InitializeResult>(LspMethods.Initialize, BuildInitializeParams(), timeout.Token)
                .ConfigureAwait(false);
            session.Features.SetCapabilities(result.Capabilities);
            if (result.Capabilities.PositionEncoding is { } encoding && encoding != "utf-16")
            {
                logger.LogWarning(
                    "The language server {Server} chose the position encoding {Encoding}, which is not utf-16",
                    name,
                    encoding);
            }
            await connection.NotifyAsync(LspMethods.Initialized, new JsonObject(), token).ConfigureAwait(false);
            lock (gate)
            {
                current = session;
            }
            await RunInitializedHookAsync(token).ConfigureAwait(false);
            return session;
        }
        catch
        {
            lock (gate)
            {
                if (current == session)
                {
                    current = null;
                }
            }
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    async Task RunInitializedHookAsync(CancellationToken token)
    {
        try
        {
            await definition.OnInitializedAsync(this, context, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(
                error, "The language server {Server} failed in its initialized hook", definition.DisplayName);
        }
    }

    internal async Task OnDocumentOpenedAsync(TextDocumentItem document, LspSession session)
    {
        lock (gate)
        {
            if (current != session || stopping.IsCancellationRequested)
            {
                return;
            }
        }
        try
        {
            await definition.OnDocumentOpenedAsync(this, context,
                new LanguageServerDocument(document.Uri, document.LanguageId, document.Version, document.Text),
                stopping.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            logger.LogError(error, "The language server {Server} failed to synchronize {Uri}",
                definition.DisplayName, document.Uri);
        }
    }

    InitializeParams BuildInitializeParams()
    {
        var root = workspace.RootPath;
        var rootUri = root is null ? null : FileUris.FromPath(root);
        var folders = rootUri is null ? null : new List<WorkspaceFolder> { new(rootUri, FolderName(root!)) };
        var initialization = definition.InitializationOptions(context);
        return new InitializeParams(
            Environment.ProcessId,
            new ClientInfo("Gaya", typeof(LanguageClient).Assembly.GetName().Version?.ToString(3)),
            null,
            root,
            rootUri,
            initialization is null ? null : FileUris.ToElement(initialization),
            ClientCapabilities.Create(),
            WorkspaceFolders: folders);
    }

    static string FolderName(string root) =>
        Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    void PublishReady(LspSession session)
    {
        List<LspDocument> attached;
        List<TaskCompletionSource<bool>> done = [];
        lock (gate)
        {
            ready = session;
            sessions++;
            state = LanguageClientState.Running;
            attached = [.. documents.Values];
            waiters.RemoveAll(entry =>
            {
                if (entry.Number > sessions)
                {
                    return false;
                }
                done.Add(entry.Waiter);
                return true;
            });
        }
        StateChanged?.Invoke(LanguageClientState.Running);
        foreach (var waiter in done)
        {
            waiter.TrySetResult(true);
        }
        foreach (var document in attached)
        {
            document.OnSessionReady(session);
        }
    }

    void PublishLost(LspSession session)
    {
        List<LspDocument> attached;
        lock (gate)
        {
            if (ready != session)
            {
                return;
            }
            ready = null;
            current = current == session ? null : current;
            attached = [.. documents.Values];
        }
        session.MarkClosed();
        foreach (var document in attached)
        {
            document.OnSessionLost(session);
        }
    }

    void SetState(LanguageClientState next)
    {
        List<TaskCompletionSource<bool>> done = [];
        lock (gate)
        {
            if (state == next)
            {
                return;
            }
            state = next;
            if (IsFinal(next))
            {
                done = [.. waiters.Select(static entry => entry.Waiter)];
                waiters.Clear();
            }
        }
        StateChanged?.Invoke(next);
        foreach (var waiter in done)
        {
            waiter.TrySetResult(false);
        }
    }

    async Task StopServerAsync(LspSession session)
    {
        try
        {
            using var shutdown = new CancellationTokenSource(options.ShutdownTimeout);
            await session.Connection.RequestAsync(LspMethods.Shutdown, null, shutdown.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or JsonRpcException or IOException)
        {
            logger.LogWarning(
                "The language server {Server} did not answer shutdown: {Reason}",
                definition.DisplayName,
                error.Message);
        }
        try
        {
            await session.Connection.NotifyAsync(LspMethods.Exit).ConfigureAwait(false);
            await session.Transport.Exited.WaitAsync(options.ExitTimeout).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException)
        {
            logger.LogWarning("The language server {Server} did not exit; killing it", definition.DisplayName);
        }
        await session.DisposeAsync().ConfigureAwait(false);
    }
}

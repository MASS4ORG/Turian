using System.Threading.Channels;

namespace Gaya.TextEditor.Lsp;

/// <summary>One editor document bound to a <see cref="LanguageClient"/>: it keeps the server's copy of the text in step
/// with the editor's, and turns the server's answers into the editor's language providers. Every message about the
/// document goes through one ordered queue, so a request made for a version is sent after the change that made it. Call
/// <see cref="Update"/> on the UI thread every frame; everything else may run on any thread.</summary>
public sealed partial class LspDocument : IDisposable
{
    readonly TextEditorState state;
    volatile LanguageClient? client;
    readonly ILogger logger;
    readonly Channel<Func<ValueTask>> queue = Channel.CreateUnbounded<Func<ValueTask>>(
        new UnboundedChannelOptions { SingleReader = true });
    readonly Lock gate = new();
    readonly Task worker;
    ITextBuffer latestBuffer;
    int latestVersion;
    bool disposed;
    volatile LspSession? session;
    int sentVersion;
    int refreshRequested;

    LspDocument(TextEditorState state, string path, string languageId, LanguageClient client, ILogger logger,
        NavigationTargets? navigation, IWorkspaceEditApplier? applier, Action<string>? notice)
    {
        this.state = state;
        this.client = client;
        this.logger = logger;
        this.navigation = navigation;
        this.applier = applier;
        this.notice = notice;
        Path = path;
        Uri = FileUris.FromPath(path);
        LanguageId = languageId;
        latestBuffer = state.Document.Buffer;
        latestVersion = state.Document.Version;
        state.Document.Changed += OnChanged;
        if (navigation is not null)
        {
            state.NavigationRequested += OnNavigationRequested;
        }
        if (applier is not null)
        {
            state.RenameRequested += OnRenameRequested;
            state.CodeActionChosen += OnCodeActionChosen;
            state.NoCodeActions += OnNoCodeActions;
        }
        worker = Task.Run(RunAsync);
    }

    /// <summary>The file path the document was attached with.</summary>
    public string Path { get; }

    /// <summary>The <c>file:</c> URI the server knows the document by.</summary>
    public string Uri { get; }

    /// <summary>The language identifier the server was told.</summary>
    public string LanguageId { get; }

    /// <summary>Completes once the document was disposed and its last message was handled.</summary>
    public Task Completion => worker;

    /// <summary>Whether the server holds the document open right now.</summary>
    public bool IsOpen => session is { IsClosed: false };

    /// <summary>Binds a document of the editor to a client; null when the client already has a document for the same
    /// file.</summary>
    /// <param name="state">The editor state whose text is mirrored.</param>
    /// <param name="path">The absolute path of the file, which becomes the document's URI.</param>
    /// <param name="languageId">The language identifier the server is told, such as <c>csharp</c>.</param>
    /// <param name="client">The client of the server that serves the file.</param>
    /// <param name="logger">Where problems are reported.</param>
    /// <param name="navigation">Where the places of go-to requests end up; the document ignores them when null.</param>
    /// <param name="applier">Applies the workspace edits that rename and code actions produce; without it the document
    /// offers neither.</param>
    /// <param name="notice">Tells the user why a rename or code action failed, on the UI thread; failures are only
    /// logged when null.</param>
    public static LspDocument? Attach(TextEditorState state, string path, string languageId, LanguageClient client,
        ILogger logger, NavigationTargets? navigation = null, IWorkspaceEditApplier? applier = null,
        Action<string>? notice = null)
    {
        var document = new LspDocument(state, path, languageId, client, logger, navigation, applier, notice);
        if (client.Attach(document))
        {
            return document;
        }
        document.Discard();
        return null;
    }

    /// <summary>Applies the work the server's answers queued for the UI thread, such as asking for diagnostics
    /// again or revealing the place a go-to request found.</summary>
    public void Update()
    {
        if (Interlocked.Exchange(ref refreshRequested, 0) != 0)
        {
            state.RefreshDiagnostics();
        }
        RunInterfaceWork();
    }

    /// <summary>Tells the server the file was saved, with its text when the server asked for it.</summary>
    public void NotifySaved()
    {
        ITextBuffer saved;
        lock (gate)
        {
            saved = latestBuffer;
        }
        Post(async () =>
        {
            if (session is not { IsClosed: false } active || !active.Features.WantsSave)
            {
                return;
            }
            var text = active.Features.WantsSaveText ? saved.Text : null;
            await active.Connection.NotifyAsync(LspMethods.DidSave,
                new DidSaveTextDocumentParams(new TextDocumentIdentifier(Uri), text)).ConfigureAwait(false);
        });
    }

    /// <summary>Closes the document on the server and stops following the editor.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            Unsubscribe();
            Interlocked.Exchange(ref navigating, null)?.Cancel();
            Interlocked.Exchange(ref acting, null)?.Cancel();
            queue.Writer.TryWrite(CloseAsync);
            queue.Writer.TryComplete();
        }
    }

    internal void OnSessionReady(LspSession ready) => Post(() => OpenAsync(ready));

    internal void OnSessionLost(LspSession lost)
    {
        if (session == lost)
        {
            session = null;
        }
    }

    internal void RequestDiagnosticsRefresh() => Interlocked.Exchange(ref refreshRequested, 1);

    /// <summary>Moves the document to another client, or to none when the definition that served it is gone.</summary>
    internal void Rebind(LanguageClient? next)
    {
        session = null;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            client = next;
        }
        if (next is not null && !next.Attach(this))
        {
            logger.LogWarning("{Path} could not be attached to the restarted language server", Path);
        }
    }

    internal int LatestVersion
    {
        get
        {
            lock (gate)
            {
                return latestVersion;
            }
        }
    }

    internal void Post(Func<ValueTask> work) => queue.Writer.TryWrite(work);

    void Discard()
    {
        Unsubscribe();
        queue.Writer.TryComplete();
    }

    void Unsubscribe()
    {
        state.Document.Changed -= OnChanged;
        state.NavigationRequested -= OnNavigationRequested;
        state.RenameRequested -= OnRenameRequested;
        state.CodeActionChosen -= OnCodeActionChosen;
        state.NoCodeActions -= OnNoCodeActions;
    }

    async Task RunAsync()
    {
        await foreach (var work in queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or JsonRpcException)
            {
                logger.LogDebug("A message about {Uri} was not delivered: {Reason}", Uri, error.Message);
            }
            catch (Exception error)
            {
                logger.LogError(error, "Handling {Uri} failed", Uri);
            }
        }
    }

    async ValueTask OpenAsync(LspSession ready)
    {
        ITextBuffer buffer;
        int version;
        lock (gate)
        {
            if (disposed || ready.IsClosed)
            {
                return;
            }
            buffer = latestBuffer;
            version = latestVersion;
        }
        sentVersion = version;
        session = ready;
        var item = new TextDocumentItem(Uri, LanguageId, version, buffer.Text);
        await ready.Connection.NotifyAsync(LspMethods.DidOpen, new DidOpenTextDocumentParams(item))
            .ConfigureAwait(false);
        if (client is { } owner)
        {
            await owner.OnDocumentOpenedAsync(item, ready).ConfigureAwait(false);
        }
    }

    async ValueTask CloseAsync()
    {
        try
        {
            if (session is { IsClosed: false } active)
            {
                session = null;
                await active.Connection.NotifyAsync(LspMethods.DidClose,
                    new DidCloseTextDocumentParams(new TextDocumentIdentifier(Uri))).ConfigureAwait(false);
            }
        }
        finally
        {
            client?.Detach(this);
        }
    }
}

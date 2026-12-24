namespace Gaya.Host;

/// <summary>
/// An open document as the dock space sees it: the identity of an <see cref="IWorkspaceDocument"/> an editor kind
/// opened, plus the history the host keeps for it.
/// </summary>
public sealed class WorkspaceDocumentTab : IDocument
{
    internal WorkspaceDocumentTab(IWorkspaceDocument document, WorkspaceDocumentHistory history)
    {
        Document = document;
        History = history;
    }

    /// <summary>The document the editor kind opened.</summary>
    public IWorkspaceDocument Document { get; }

    /// <summary>The steps Undo and Redo reach for this document.</summary>
    public WorkspaceDocumentHistory History { get; }

    /// <inheritdoc />
    public string Id => Document.Id;

    /// <inheritdoc />
    public string Kind => Document.Kind;

    /// <inheritdoc />
    public string Title => Document.Title;

    /// <inheritdoc />
    public string? SourcePath => Document.SourcePath;
}

/// <summary>
/// The documents a host without a document model of its own opens: it asks the <see cref="IWorkspaceDocumentKind"/>
/// services which one edits a file, shows the result as a tab and saves it. It names the files with unsaved edits
/// through <see cref="IUnsavedDocuments"/>.
/// </summary>
public sealed class WorkspaceDocuments : ISourceOpener, IDiffOpener, IDocumentTabs, IUnsavedDocuments,
    IDisposable
{
    /// <summary>The prefix of the id of a document opened from a file.</summary>
    public const string FilePrefix = "file:";

    readonly IServiceProvider services;
    readonly IDocumentService documents;
    readonly ILogger logger;
    readonly Dictionary<string, WorkspaceDocumentTab> tabs = new(StringComparer.Ordinal);
    string? passingDiff;

    /// <summary>Follows the document service, so a document closed elsewhere is released here too.</summary>
    /// <param name="services">Resolves the document kinds when a file is first opened.</param>
    /// <param name="documents">The open documents the dock space shows.</param>
    /// <param name="logger">Receives what could not be opened, saved or undone.</param>
    public WorkspaceDocuments(IServiceProvider services, IDocumentService documents, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(logger);

        this.services = services;
        this.documents = documents;
        this.logger = logger;
        documents.Closed += OnClosed;
    }

    /// <summary>Raised when a document opened, closed or may have changed its title or dirty state.</summary>
    public event Action? Changed;

    /// <summary>The open documents, in the order they were opened.</summary>
    public IReadOnlyList<WorkspaceDocumentTab> Tabs => [.. documents.Documents.OfType<WorkspaceDocumentTab>()];

    /// <summary>The active document, or null when another kind of document or none is active.</summary>
    public WorkspaceDocumentTab? Active => documents.Active as WorkspaceDocumentTab;

    /// <summary>The documents with unsaved edits.</summary>
    public IReadOnlyList<WorkspaceDocumentTab> Dirty => [.. Tabs.Where(static tab => tab.Document.IsDirty)];

    /// <inheritdoc />
    public IReadOnlyCollection<string> UnsavedPaths =>
        [.. Dirty.SelectMany(static tab => tab.Document.UnsavedPaths)];

    /// <summary>The id a file's document has: equal for every spelling of the path, lowercased where case is ignored.</summary>
    /// <param name="path">Path of the file.</param>
    /// <returns>The prefix and the full path.</returns>
    public static string IdFor(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return FilePrefix + (OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full);
    }

    /// <inheritdoc />
    public bool CanOpenInStudio(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return KindFor(Path.GetFullPath(path)) is not null;
    }

    /// <inheritdoc />
    public Task<bool> OpenAsync(string path, int line = 0, int column = 0, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellation.ThrowIfCancellationRequested();

        return Task.FromResult(Open(Path.GetFullPath(path), line, column));
    }

    /// <inheritdoc />
    public bool OpenDiff(IFileComparison comparison, bool keep = true)
    {
        ArgumentNullException.ThrowIfNull(comparison);

        var id = DiffDocuments.IdFor(comparison);
        var previous = passingDiff;
        if (tabs.ContainsKey(id))
        {
            documents.Activate(id);
            passingDiff = keep && passingDiff == id ? null : passingDiff;
            return true;
        }

        if (services.GetServices<IWorkspaceDocumentKind>().OfType<IDiffDocumentKind>().FirstOrDefault() is not { } kind)
        {
            return false;
        }

        if (!OpenTab(id, history =>
            {
                var file = new FileInfo(comparison.Path);
                return kind.OpenDiff(comparison,
                    new DocumentOpenContext(file.FullName, id, file is { Exists: true, IsReadOnly: true }, history));
            }))
        {
            return false;
        }

        // Closed after the new one opened, so the dock layout does not change in between.
        if (previous is not null && tabs.TryGetValue(previous, out var replaced) && !keep && !replaced.Document.IsDirty)
        {
            Close(replaced);
        }

        passingDiff = keep ? previous : id;
        return true;
    }

    /// <inheritdoc />
    public bool OpenTab(string id, Func<IDocumentHistory, IWorkspaceDocument> create)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(create);

        if (tabs.ContainsKey(id))
        {
            documents.Activate(id);
            return true;
        }

        try
        {
            var history = new WorkspaceDocumentHistory();
            Show(new WorkspaceDocumentTab(create(history), history));
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The document {Id} could not open", id);
            return false;
        }
    }

    /// <summary>
    /// Writes a document's edits to its source. A kind that throws, or that reports success but stays dirty, fails
    /// the save, so a document is never closed over edits that were not written.
    /// </summary>
    /// <param name="tab">The document.</param>
    /// <param name="overwrite">Whether to replace a source that changed on disk since the document read it.</param>
    /// <returns>Whether the source was written, and why not.</returns>
    public DocumentSaveResult Save(WorkspaceDocumentTab tab, bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(tab);

        var document = tab.Document;
        var result = SaveDocument(document, overwrite);
        if (!result.Succeeded)
        {
            logger.LogError("{Title} was not saved: {Error}", document.Title, result.Error);
            services.GetService<INotifications>()?.Show(result.Error!, StatusKind.Error);
            return result;
        }

        ((IDocumentHistory)tab.History).Seal();
        Changed?.Invoke();
        return result;
    }

    DocumentSaveResult SaveDocument(IWorkspaceDocument document, bool overwrite)
    {
        try
        {
            if (!document.IsDirty)
            {
                return DocumentSaveResult.Saved;
            }

            if (document.IsReadOnly)
            {
                return DocumentSaveResult.Failed($"{document.Title} is read-only.");
            }

            if (document.Conflict is { } conflict && !overwrite)
            {
                return DocumentSaveResult.Failed(conflict);
            }

            var result = document.Save(overwrite);
            return result.Succeeded && document.IsDirty
                ? DocumentSaveResult.Failed($"{document.Title} still has unsaved changes after saving.")
                : result;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A document kind could not save {Title}", document.Title);
            return DocumentSaveResult.Failed(string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
        }
    }

    /// <summary>Writes every document with unsaved edits.</summary>
    /// <returns>True when none is left unsaved; the failures are logged.</returns>
    public bool SaveAll() => Dirty.Aggregate(true, (saved, tab) => Save(tab).Succeeded && saved);

    /// <summary>Closes a document, dropping its unsaved edits.</summary>
    /// <param name="tab">The document.</param>
    public void Close(WorkspaceDocumentTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);

        if (!documents.Close(tab.Id))
        {
            Release(tab);
        }
    }

    /// <summary>Reverts the active document's latest step.</summary>
    public void Undo() => Run(Active?.History, static history => history.Undo());

    /// <summary>Reapplies the active document's latest undone step.</summary>
    public void Redo() => Run(Active?.History, static history => history.Redo());

    /// <inheritdoc />
    public void Dispose()
    {
        documents.Closed -= OnClosed;
        foreach (var tab in tabs.Values.ToArray())
        {
            Release(tab);
        }
    }

    IWorkspaceDocumentKind? KindFor(string path)
    {
        foreach (var kind in services.GetServices<IWorkspaceDocumentKind>().OrderBy(static kind => kind.IsFallback))
        {
            try
            {
                if (kind.CanOpen(path))
                {
                    return kind;
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Document kind {Kind} could not check {Path}", kind.Id, path);
            }
        }

        return null;
    }

    bool Open(string path, int line, int column)
    {
        var id = IdFor(path);
        if (tabs.TryGetValue(id, out var open))
        {
            documents.Activate(id);
            Reveal(open, line, column);
            return true;
        }

        if (!File.Exists(path) || KindFor(path) is not { } kind)
        {
            return false;
        }

        var history = new WorkspaceDocumentHistory();
        WorkspaceDocumentTab tab;
        try
        {
            var document = kind.Open(new DocumentOpenContext(path, id, new FileInfo(path).IsReadOnly, history))
                           ?? throw new InvalidOperationException($"{kind.Id} returned no document.");
            tab = new WorkspaceDocumentTab(document, history);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Document kind {Kind} could not open {Path}", kind.Id, path);
            return false;
        }

        Show(tab);
        Reveal(tab, line, column);
        return true;
    }

    void Show(WorkspaceDocumentTab tab)
    {
        tabs[tab.Id] = tab;
        tab.Document.Changed += OnDocumentChanged;
        documents.Open(tab);
        Changed?.Invoke();
    }

    static void Reveal(WorkspaceDocumentTab tab, int line, int column)
    {
        if (line > 0 && tab.Document is INavigableDocument navigable)
        {
            navigable.Reveal(line, Math.Max(1, column));
        }
    }

    void Run(WorkspaceDocumentHistory? history, Action<WorkspaceDocumentHistory> step)
    {
        if (history is null)
        {
            return;
        }

        try
        {
            step(history);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A history step failed");
        }

        Changed?.Invoke();
    }

    void OnDocumentChanged() => Changed?.Invoke();

    void OnClosed(IDocument closed)
    {
        if (closed is WorkspaceDocumentTab tab)
        {
            Release(tab);
        }
    }

    void Release(WorkspaceDocumentTab tab)
    {
        if (!tabs.Remove(tab.Id))
        {
            return;
        }

        tab.Document.Changed -= OnDocumentChanged;
        try
        {
            tab.Document.Dispose();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Closing {Title} failed", tab.Title);
        }

        Changed?.Invoke();
    }
}

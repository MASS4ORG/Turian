using System.Diagnostics;

namespace Gaya.TextEditor;

/// <summary>
/// A tab that shows and edits the matches of a query in the files of the open folder. Call <see cref="Update"/> on the
/// UI thread each frame.
/// </summary>
sealed class SearchDocument : IWorkspaceDocument
{
    /// <summary>The start of the id of a search tab.</summary>
    internal const string IdPrefix = "search:";

    const int TitleLength = 24;
    static readonly TimeSpan TypingDelay = TimeSpan.FromMilliseconds(300);

    readonly IWorkspaceContext? workspace;
    readonly FileSearch engine;
    readonly INotifications? notifications;
    readonly Dictionary<string, LanguageServices> languages = new(StringComparer.Ordinal);
    (SearchQuery Query, Task<SearchResult> Result, CancellationTokenSource Cancellation)? running;
    List<SearchFile> files = [];
    SearchFile? current;
    long changedAt;
    bool pending;

    /// <summary>Opens a search tab.</summary>
    /// <param name="id">The id of the workspace document.</param>
    /// <param name="history">The undo history of the tab.</param>
    /// <param name="preferences">The settings the editors follow.</param>
    /// <param name="registry">The open text documents.</param>
    /// <param name="workspace">Names the folder to search, or null when the host has none.</param>
    /// <param name="listing">Lists the files worth searching, or null to walk the folder.</param>
    /// <param name="logger">Where failures are reported.</param>
    /// <param name="notifications">Tells the user what was not replaced, or null.</param>
    public SearchDocument(string id, IDocumentHistory history, TextEditorPreferences preferences,
        OpenTextDocuments registry, IWorkspaceContext? workspace, IWorkspaceFiles? listing, ILogger logger,
        INotifications? notifications = null)
    {
        (Id, History, Preferences, Registry, Logger) = (id, new SharedHistory(history), preferences, registry, logger);
        this.workspace = workspace;
        this.notifications = notifications;
        engine = new FileSearch(listing);
        registry.Add(this);
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public string Kind => TextDocumentKind.KindId;

    /// <inheritdoc />
    public string Title => Query.Text.Trim() switch
    {
        "" => "Search",
        { Length: > TitleLength } text => string.Concat(text.AsSpan(0, TitleLength), "…"),
        var text => text,
    };

    /// <inheritdoc />
    public string Icon => Icons.Search;

    /// <inheritdoc />
    public string? SourcePath => null;

    /// <inheritdoc />
    public bool IsDirty => files.Exists(static file => file.IsDirty);

    /// <inheritdoc />
    public IReadOnlyCollection<string> UnsavedPaths =>
        [.. files.Where(static file => file.IsDirty).Select(static file => file.Path)];

    /// <inheritdoc />
    public bool IsReadOnly => false;

    /// <summary>Always null: a file that changed on disk says so in its own block and does not stop the others.</summary>
    public string? Conflict => null;

    /// <summary>Whether the tab was closed.</summary>
    public bool IsDisposed { get; private set; }

    internal IDocumentHistory History { get; }

    internal TextEditorPreferences Preferences { get; }

    internal OpenTextDocuments Registry { get; }

    internal ILogger Logger { get; }

    /// <summary>The folder that is searched, or null when none is open.</summary>
    internal string? Root => workspace?.RootPath;

    /// <summary>What to look for as entered; a change searches again shortly after.</summary>
    internal SearchQuery Query
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            (pending, changedAt) = (true, Stopwatch.GetTimestamp());
            RaiseChanged();
        }
    } = new(string.Empty);

    /// <summary>What <see cref="Files"/> were searched for, or null before the first search.</summary>
    internal SearchQuery? Shown { get; private set; }

    /// <summary>What replaces a match.</summary>
    internal string Replacement { get; set; } = string.Empty;

    /// <summary>Whether the replacement shows.</summary>
    internal bool ShowsReplace { get; set; }

    /// <summary>Whether the file filters show.</summary>
    internal bool ShowsFilters { get; set; }

    /// <summary>Whether the query field takes the focus the next time it shows.</summary>
    internal bool FocusRequested { get; set; } = true;

    /// <summary>The files with a match or with unsaved edits, sorted by path.</summary>
    internal IReadOnlyList<SearchFile> Files => files;

    /// <summary>The number of matches.</summary>
    internal int Total => files.Sum(static file => file.Count);

    /// <summary>Whether there are more matches than the search reports.</summary>
    internal bool IsCut { get; private set; }

    /// <summary>What went wrong with the last search, or null.</summary>
    internal string? Message { get; private set; }

    /// <summary>Whether the files do not answer the query yet.</summary>
    internal bool IsWaiting => pending || running is not null;

    /// <summary>The place to scroll to, which the panel takes.</summary>
    internal (SearchFile File, int Line)? Target { get; set; }

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>Searches when the query rested for a moment, shows a finished search and follows the files.</summary>
    public void Update()
    {
        if (IsDisposed)
        {
            return;
        }

        if (running is { Result: { IsCompleted: true } result } finished)
        {
            running = null;
            finished.Cancellation.Dispose();
            Apply(finished.Query, result.Result);
        }

        if (pending && Stopwatch.GetElapsedTime(changedAt) >= TypingDelay)
        {
            Start();
        }

        foreach (var file in files)
        {
            file.Update(Preferences);
        }
    }

    /// <summary>Searches now, without waiting for the query to rest.</summary>
    internal void Start()
    {
        pending = false;
        running?.Cancellation.Cancel();
        running = null;
        var query = Query;
        if (query.Text.Length == 0 || Root is not { } root)
        {
            Apply(query, new SearchResult([]));
            return;
        }

        var open = new Dictionary<string, ITextBuffer>(StringComparer.FromComparison(SourcePaths.Comparison));
        foreach (var document in Registry.All)
        {
            open.TryAdd(document.SourcePath, document.State.Document.Buffer);
        }

        var cancellation = new CancellationTokenSource();
        var limit = Math.Max(1, Preferences.SearchMatchLimit);
        running = (query, Task.Run(() => RunAsync(query, root, open, limit, cancellation.Token)), cancellation);
    }

    /// <summary>Shows the text of an editor that opened in another tab, when the search shows its file.</summary>
    internal void Follow(string path) =>
        files.Find(file => file.State is not null && SourcePaths.Same(file.Path, path))?.Load();

    /// <summary>Remembers the file the user is in, from which the next match is looked for.</summary>
    internal void Enter(SearchFile file) => current = file;

    /// <summary>The position of the selected match among all, from 1, or 0 when none is selected.</summary>
    internal int CurrentIndex()
    {
        if (current is null || CurrentMatch(current) is not (var index and >= 0))
        {
            return 0;
        }

        return files.TakeWhile(file => !ReferenceEquals(file, current)).Sum(static file => file.Count) + index + 1;
    }

    /// <summary>Selects the next or previous match, going on in the next file and around at the end.</summary>
    internal void Go(bool forward)
    {
        var at = current is null ? -1 : files.IndexOf(current);
        if (at >= 0 && current!.State is { } state)
        {
            var selection = state.Document.Primary;
            var matches = current.Matches;
            var near = forward
                ? matches.FirstOrDefault(match => match.Start >= selection.End)
                : matches.LastOrDefault(match => match.End <= selection.Start);
            if (near.Length > 0)
            {
                Select(current, near);
                return;
            }
        }

        at = at < 0 && !forward ? 0 : at;
        for (var i = 1; i <= files.Count; i++)
        {
            var file = files[((at + (forward ? i : -i)) % files.Count + files.Count) % files.Count];
            if (file.Count > 0 && file.Load() is not null && file.Matches is { Count: > 0 } matches)
            {
                Select(file, forward ? matches[0] : matches[^1]);
                return;
            }
        }
    }

    /// <summary>Whether the matches shown answer the query as entered, so replacing them does what it says.</summary>
    internal bool CanReplace => !IsWaiting && Shown == Query && Total > 0;

    /// <summary>Replaces the selected match and selects the next one; without a selected match only selects one.</summary>
    internal void ReplaceNext()
    {
        if (!CanReplace)
        {
            return;
        }

        if (current is { State: { } state } file && CurrentMatch(file) is >= 0 and var index)
        {
            if (state.Settings.ReadOnly)
            {
                notifications?.Show($"{Path.GetFileName(file.Path)} is read-only.", StatusKind.Warning);
            }
            else
            {
                var match = file.Matches[index];
                state.Find.Replacement = Replacement;
                file.Edit([new TextEdit(match.Start, match.Length,
                    state.Find.ReplacementFor(state.Document, match))], "Replace");
            }
        }

        Go(forward: true);
    }

    /// <summary>Replaces every match in every file; nothing is written until the tab is saved.</summary>
    internal void ReplaceAll()
    {
        if (!CanReplace)
        {
            return;
        }

        var skipped = new List<string>();
        using (History.BeginGroup("Replace all"))
        {
            foreach (var file in files.Where(static file => file.Count > 0).ToArray())
            {
                if (file.Load() is { Settings.ReadOnly: false })
                {
                    file.ReplaceAll(Replacement);
                }
                else
                {
                    skipped.Add(SourcePaths.Label(file.Path, Root));
                }
            }
        }

        if (skipped.Count > 0)
        {
            notifications?.Show($"Not changed because they cannot be written: {string.Join(", ", skipped)}",
                StatusKind.Warning);
        }
    }

    /// <summary>Records an edit of a file another tab has open, whose own history holds the step that is undone.</summary>
    internal void RecordShared(string path, string label, string before, string after) => History.Record(label,
        () => StepShared(path, undo: true, after, before), () => StepShared(path, undo: false, before, after));

    void StepShared(string path, bool undo, string from, string to)
    {
        if (Registry.FindByPath(path) is not { } document || ReferenceEquals(document.History, History)
            || !document.Step(undo, from, to))
        {
            notifications?.Show($"{Path.GetFileName(path)} changed since, so it was left as it is.", StatusKind.Warning);
        }
    }

    /// <summary>Writes every file with unsaved edits; one that fails does not keep the others from being written.</summary>
    /// <param name="overwrite">Whether to replace files that changed on disk since they were read.</param>
    public DocumentSaveResult Save(bool overwrite = false)
    {
        var failures = files.Where(static file => file.IsDirty)
            .Select(file => (file.Path, Error: file.Save(overwrite)))
            .Where(static outcome => outcome.Error is not null)
            .Select(static outcome => $"{Path.GetFileName(outcome.Path)}: {outcome.Error}").ToArray();
        RaiseChanged();
        return failures.Length == 0 ? DocumentSaveResult.Saved : DocumentSaveResult.Failed(string.Join(" ", failures));
    }

    /// <inheritdoc />
    public void Reload()
    {
        foreach (var file in files)
        {
            file.Reload();
        }

        Start();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        Registry.Remove(this);
        running?.Cancellation.Cancel();
        foreach (var file in files)
        {
            file.Dispose();
        }
    }

    internal void RaiseChanged() => Changed?.Invoke();

    // Only the colors of the language apply: its folds and problems belong to the file's own editor.
    internal LanguageServices LanguageOf(string path)
    {
        var id = FileLanguages.IdOf(path) ?? FileLanguages.PlainText;
        if (!languages.TryGetValue(id, out var language))
        {
            language = new LanguageServices { Highlighter = LanguageServices.ForLanguage(id).Highlighter };
            languages.Add(id, language);
        }

        return language;
    }

    void Select(SearchFile file, FindMatch match)
    {
        current = file;
        Target = (file, file.Select(match));
    }

    static int CurrentMatch(SearchFile file)
    {
        if (file.State is not { } state)
        {
            return -1;
        }

        var selection = state.Document.Primary;
        var matches = file.Matches;
        for (var i = 0; i < matches.Count; i++)
        {
            if (matches[i].Start == selection.Start && matches[i].End == selection.End)
            {
                return i;
            }
        }

        return -1;
    }

    async Task<SearchResult> RunAsync(SearchQuery query, string root, Dictionary<string, ITextBuffer> open,
        int limit, CancellationToken cancellation)
    {
        try
        {
            return await engine.RunAsync(query, root, open, limit, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SearchResult([]);
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "The files of {Root} could not be searched", root);
            return new SearchResult([], Error: exception.Message);
        }
    }

    // A file found again keeps its editor, and one with edits that are nowhere else stays in the list.
    void Apply(SearchQuery query, SearchResult result)
    {
        (Shown, IsCut, Message) = (query, result.IsCut, result.Error);
        var known = files.ToDictionary(static file => file.Path, StringComparer.Ordinal);
        var next = new List<SearchFile>();
        foreach (var found in result.Files)
        {
            if (known.Remove(found.Path, out var file))
            {
                file.Show(found);
            }
            else
            {
                file = new SearchFile(this, found);
            }

            next.Add(file);
        }

        foreach (var file in known.Values)
        {
            if (file.KeepsEdits)
            {
                file.Show(new FileMatches(file.Path, 0, file.Excerpts));
                next.Add(file);
            }
            else
            {
                file.Dispose();
            }
        }

        files = [.. next.OrderBy(static file => file.Path, StringComparer.OrdinalIgnoreCase)];
        if (current is not null && !files.Contains(current))
        {
            current = null;
        }

        RaiseChanged();
    }

    /// <summary>The history of the tab as one of its files sees it: reading one file again keeps the others' steps.</summary>
    sealed class SharedHistory(IDocumentHistory inner) : IDocumentHistory
    {
        public Guid? LatestStepId => inner.LatestStepId;

        public bool CanUndo => inner.CanUndo;

        public bool CanRedo => inner.CanRedo;

        public string? UndoLabel => inner.UndoLabel;

        public string? RedoLabel => inner.RedoLabel;

        public void Seal() => inner.Seal();

        public void Record(string label, Action undo, Action redo) => inner.Record(label, undo, redo);

        public IDisposable BeginGroup(string label) => inner.BeginGroup(label);

        public void Undo() => inner.Undo();

        public void Redo() => inner.Redo();

        public void Clear()
        {
        }
    }
}

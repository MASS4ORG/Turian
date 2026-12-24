namespace Gaya.TextEditor;

/// <summary>
/// A tab that shows two versions of a file side by side. When the newer one is the file on disk its column edits the
/// text of the file's own editor. Both are compared again when the text or the comparison changes; call
/// <see cref="Update"/> on the UI thread each frame.
/// </summary>
public sealed partial class DiffDocument : IWorkspaceDocument
{
    const int MaxBytes = 8 * 1024 * 1024;

    readonly IFileComparison comparison;
    readonly DocumentOpenContext context;
    readonly TextEditorPreferences preferences;
    readonly OpenTextDocuments? registry;
    readonly ILogger logger;
    readonly LanguageServices language;
    readonly CancellationTokenSource closing = new();
    volatile Answer? answer;
    volatile bool stale = true;
    TextWorkspaceDocument? working;
    bool ownsWorking;
    bool cannotEdit;
    int comparedVersion = -1;
    bool showsAll;
    FileVersions? shown;
    string? note;

    // Null versions mean that the read failed.
    sealed record Answer(FileVersions? Versions, DiffContent? Content, string? Message, TextWorkspaceDocument? Source,
        int Version);

    /// <summary>Opens a comparison.</summary>
    /// <param name="comparison">The versions to show.</param>
    /// <param name="context">The id of the workspace document, whether it may be edited and its undo history.</param>
    /// <param name="preferences">The settings the editors follow.</param>
    /// <param name="registry">Where the document makes itself known to its panel, or null for none.</param>
    /// <param name="staging">Stages single changes, or null when nothing can.</param>
    /// <param name="logger">Where a failed read is reported.</param>
    public DiffDocument(IFileComparison comparison, DocumentOpenContext context, TextEditorPreferences preferences,
        OpenTextDocuments? registry, IStagedFiles? staging, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(logger);
        this.comparison = comparison;
        this.context = context;
        this.preferences = preferences;
        this.registry = registry;
        this.logger = logger;
        Staging = comparison.Newer == ComparedVersion.Fixed ? null : staging;

        // Only the colors of the language apply: its folds and problems would hide the ones of the comparison.
        language = new LanguageServices
        {
            Highlighter = LanguageServices
                .ForLanguage(FileLanguages.IdOf(comparison.Path) ?? FileLanguages.PlainText).Highlighter,
        };
        Before = CreateReadOnly();
        After = CreateReadOnly();
        comparison.Changed += MarkStale;
        registry?.Add(this);
    }

    /// <inheritdoc />
    public string Id => context.DocumentId;

    /// <inheritdoc />
    public string Kind => TextDocumentKind.KindId;

    /// <inheritdoc />
    public string Title => comparison.Title;

    /// <summary>The edited file, or null when the comparison cannot be edited.</summary>
    public string? SourcePath => comparison.Newer == ComparedVersion.WorkingFile ? comparison.Path : null;

    /// <summary>The absolute path of the compared file.</summary>
    public string ComparedPath => comparison.Path;

    /// <summary>The editor of the older version.</summary>
    public TextEditorState Before { get; }

    /// <summary>The editor of the newer version, replaced when the file's own editor opens or closes.</summary>
    public TextEditorState After { get; private set; }

    /// <inheritdoc />
    public bool IsDirty => working is { IsDirty: true };

    /// <inheritdoc />
    public bool IsReadOnly => comparison.Newer != ComparedVersion.WorkingFile || context.IsReadOnly
        || working is { IsReadOnly: true };

    /// <inheritdoc />
    public string? Conflict => working?.Conflict;

    /// <summary>What the panel says instead of or above the columns, or null.</summary>
    public string? Message { get; private set; }

    /// <summary>Whether the versions are being read or compared.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>Whether the tab was closed.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>The rows of the columns, or null while nothing can be shown.</summary>
    internal DiffContent? Content { get; private set; }

    /// <summary>
    /// The editor of the file whose text the newer version shows, or null for a version that cannot change.
    /// </summary>
    internal TextWorkspaceDocument? Working => working;

    /// <summary>Stages the changes shown, or null when nothing can.</summary>
    internal IStagedFiles? Staging { get; }

    /// <summary>Whether the text is still the one <see cref="Content"/> was made from.</summary>
    internal bool IsCurrent => comparedVersion == After.Document.Version;

    /// <summary>Whether the newer version's file still exists.</summary>
    internal bool HasFile => shown?.After is not null;

    /// <summary>Whether the text changed since it was compared, so the panel keeps drawing frames.</summary>
    internal bool IsWaiting => IsLoading || stale || (working is not null && !IsCurrent);

    /// <summary>Whether unchanged lines show too, instead of only those around the changes.</summary>
    internal bool ShowsAll
    {
        get => showsAll;
        set
        {
            showsAll = value;
            Fold(static _ => true);
        }
    }

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public DocumentSaveResult Save(bool overwrite = false) =>
        working?.Save(overwrite) ?? DocumentSaveResult.Failed("This comparison cannot be saved.");

    /// <inheritdoc />
    public void Reload()
    {
        working?.Reload();
        MarkStale();
    }

    /// <summary>Starts a comparison when a version may have changed and shows a finished one.</summary>
    public void Update()
    {
        if (IsDisposed)
        {
            return;
        }

        FollowFile();
        if (answer is { } finished)
        {
            answer = null;
            IsLoading = false;
            Apply(finished);
        }

        if (!IsLoading && (stale || (working is not null && !IsCurrent)))
        {
            Start();
        }
    }

    /// <summary>Shows the change after or before the one the newer version's caret is on.</summary>
    /// <param name="forward">Whether to go down.</param>
    internal void GoToChange(bool forward)
    {
        if (Content is not { Changes.Hunks: { Count: > 0 } hunks })
        {
            return;
        }

        var line = CurrentLine() - 1;
        After.GoTo(forward
            ? hunks.FirstOrDefault(hunk => hunk.AfterStart > line, hunks[0]).AfterStart
            : hunks.LastOrDefault(hunk => hunk.AfterStart < line, hunks[^1]).AfterStart, 0);
    }

    /// <summary>The 1-based line of the newer version's caret.</summary>
    internal int CurrentLine() => After.Document.Buffer.LineOf(After.Document.Primary.Caret) + 1;

    /// <summary>How a line of the newer version is shown; the marks follow edits until the next comparison.</summary>
    internal LineAppearance AfterAt(int line)
    {
        foreach (var run in After.Changes.All)
        {
            if (line >= run.Line && line < run.Line + run.Count)
            {
                return new LineAppearance(line + 1, LineChangeKind.Added,
                    IsCurrent ? Content?.AfterWords.GetValueOrDefault(line) : null);
            }
        }

        return new LineAppearance(line + 1);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        comparison.Changed -= MarkStale;
        registry?.Remove(this);
        closing.Cancel();
        LetGo();
    }

    TextEditorState CreateReadOnly() =>
        new(string.Empty, language) { Settings = new TextEditorSettings { ReadOnly = true } };

    void MarkStale() => stale = true;

    void RaiseChanged() => Changed?.Invoke();
}

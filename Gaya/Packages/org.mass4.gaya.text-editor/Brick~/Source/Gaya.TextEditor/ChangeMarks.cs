using System.Diagnostics;

namespace Gaya.TextEditor;

/// <summary>
/// Marks the lines of a document that differ from the last commit and shows one change in place. The committed text is
/// read and compared off the UI thread, only while the document is drawn; call <see cref="Update"/> on the UI thread
/// each frame.
/// </summary>
sealed class ChangeMarks : IDisposable
{
    const int MaxLength = 4 * 1024 * 1024;

    readonly ICommittedFiles files;
    readonly TextWorkspaceDocument document;
    readonly TextEditorState state;
    readonly ILogger logger;
    readonly CancellationTokenSource closing = new();
    volatile bool stale = true;
    volatile Answer? answer;
    (byte[]? Before, byte[]? Staged) versions;
    int comparedVersion = -1;
    int seenVersion = -1;
    long changedAt;
    int? shownLine;

    sealed record Answer((byte[]? Before, byte[]? Staged) Versions, TextChanges? Changes, int Version);

    /// <summary>Follows a file's committed text until disposed.</summary>
    public ChangeMarks(ICommittedFiles files, IStagedFiles? staging, TextWorkspaceDocument document, ILogger logger)
    {
        this.files = files;
        this.document = document;
        this.logger = logger;
        state = document.State;
        Staging = staging;
        files.Changed += MarkStale;
        state.ChangePressed += Toggle;
    }

    /// <summary>How long the text must rest before it is compared again.</summary>
    internal TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Stages single changes, or null when nothing can.</summary>
    internal IStagedFiles? Staging { get; }

    /// <summary>What differs, or null while that is unknown or the text changed since.</summary>
    internal TextChanges? Current { get; private set; }

    /// <summary>The change shown in place with the lines it replaced, or null.</summary>
    internal DiffHunk? Shown { get; private set; }

    /// <summary>Whether a comparison is due or running, so the panel keeps drawing frames.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Whether the text changed since it was last compared.</summary>
    public bool IsWaiting => IsBusy || comparedVersion != state.Document.Version;

    /// <summary>Shows a finished comparison and starts the next one that is due.</summary>
    public void Update()
    {
        var version = state.Document.Version;
        if (answer is { } finished)
        {
            answer = null;
            IsBusy = false;
            versions = finished.Versions;
            comparedVersion = finished.Version;

            // The marks of an older text would sit on wrong lines; the next comparison replaces them.
            if (finished.Version == version)
            {
                state.Changes.Set(finished.Changes is { } changes ? Runs(changes.Hunks) : []);
                Current = finished.Changes;
                Show(shownLine is null ? null : state.Gaps.Count > 0 ? state.Gaps[0].Line : shownLine);
            }
        }

        if (version != seenVersion)
        {
            seenVersion = version;
            changedAt = Stopwatch.GetTimestamp();
            Current = comparedVersion == version ? Current : null;
        }

        var due = stale || (comparedVersion != version && Stopwatch.GetElapsedTime(changedAt) >= Delay);
        if (!IsBusy && due && !closing.IsCancellationRequested)
        {
            Start(version);
        }
    }

    /// <summary>Shows the change on a line in place, or none.</summary>
    /// <param name="line">The line, or null to hide the change shown.</param>
    internal void Show(int? line)
    {
        Shown = line is { } at ? Current?.At(at) : null;
        shownLine = Shown?.AfterStart;
        state.Gaps = Shown is { BeforeCount: > 0 } hunk && Current is { } changes
            ? [new LineGap(hunk.AfterStart, hunk.BeforeCount,
                [.. changes.Before.Skip(hunk.BeforeStart).Take(hunk.BeforeCount)])]
            : [];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        files.Changed -= MarkStale;
        state.ChangePressed -= Toggle;
        closing.Cancel();
    }

    /// <summary>The marks of a list of changes.</summary>
    internal static IReadOnlyList<LineChange> Runs(IReadOnlyList<DiffHunk> hunks) =>
    [
        .. hunks.Select(static hunk => new LineChange(hunk.AfterStart, hunk.AfterCount,
            hunk.AfterCount == 0 ? LineChangeKind.Removed
            : hunk.BeforeCount == 0 ? LineChangeKind.Added : LineChangeKind.Modified)),
    ];

    void MarkStale() => stale = true;

    void Toggle(LineChange change) => Show(shownLine == change.Line ? null : change.Line);

    void Start(int version)
    {
        var reads = stale;
        var known = versions;
        var content = document.CaptureContent();
        var length = state.Document.Buffer.Length;
        stale = false;
        IsBusy = true;
        _ = Task.Run(async () =>
        {
            try
            {
                known = reads ? await ReadAsync().ConfigureAwait(false) : known;
                var changes = known.Before is null || length > MaxLength
                    ? null : TextChanges.Create(known.Before, known.Staged, content());
                answer = new Answer(known, changes, version);
            }
            catch (Exception exception)
            {
                if (!closing.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "The committed text of {Path} could not be read", document.SourcePath);
                }

                answer = new Answer((null, null), null, version);
            }
        });
    }

    async Task<(byte[]? Before, byte[]? Staged)> ReadAsync()
    {
        var bytes = await files.ReadAsync(document.SourcePath, closing.Token).ConfigureAwait(false);
        return bytes is null || bytes.Length > MaxLength ? (null, null)
            : (bytes, Staging is null ? null
                : await Staging.ReadStagedAsync(document.SourcePath, closing.Token).ConfigureAwait(false));
    }
}

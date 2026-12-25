namespace Gaya.TextEditor;

public sealed partial class DiffDocument
{
    /// <summary>
    /// Edits the text of the file's own editor while one is open, so both tabs show the same unsaved text, and opens
    /// the file here when none is.
    /// </summary>
    internal void FollowFile()
    {
        if (comparison.Newer != ComparedVersion.WorkingFile || shown is null || Content is null)
        {
            return;
        }

        var open = registry?.FindShared(comparison.Path, ownsWorking ? working : null);
        if (open is not null && !ReferenceEquals(open, working))
        {
            var unsaved = working is { IsDisposed: false, IsDirty: true } edited ? edited.State.Text : null;
            Attach(open, owned: false);
            if (unsaved is not null && !open.IsDirty)
            {
                open.State.ApplyEdits([new TextEdit(0, open.State.Document.Buffer.Length, unsaved)], "Edit text");
            }
        }
        else if (open is null && !cannotEdit && working is null or { IsDisposed: true })
        {
            OpenFile();
        }

        if (working is not null && After.Settings != working.State.Settings)
        {
            After.Settings = working.State.Settings;
        }
    }

    void OpenFile()
    {
        try
        {
            if (shown?.After is not null && File.Exists(comparison.Path))
            {
                Attach(new TextWorkspaceDocument(context with { SourcePath = comparison.Path }, preferences, registry,
                    logger), owned: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            cannotEdit = true;
            logger.LogWarning(exception, "{Path} could not be opened for editing", comparison.Path);
        }
    }

    void Attach(TextWorkspaceDocument document, bool owned)
    {
        var (scrollX, scrollY) = (After.ScrollX, After.ScrollY);
        LetGo();
        (working, ownsWorking) = (document, owned);
        After = document.CreateView(language);
        (After.ScrollX, After.ScrollY) = (scrollX, scrollY);
        document.Changed += RaiseChanged;
        MarkLines();
        Fold(static _ => true);
        comparedVersion = -1;
        RaiseChanged();
    }

    void LetGo()
    {
        if (working is null)
        {
            return;
        }

        After.Detach();
        working.Changed -= RaiseChanged;
        if (ownsWorking)
        {
            working.Dispose();
        }

        working = null;
    }

    void Start()
    {
        var reads = stale || shown is null;
        var previous = shown;
        var source = working;
        var content = source?.CaptureContent();
        var version = After.Document.Version;
        stale = false;
        IsLoading = true;
        _ = Task.Run(async () =>
            answer = await CompareAsync(reads ? null : previous, content, closing.Token).ConfigureAwait(false) with
            {
                Source = source,
                Version = version,
            });
    }

    async Task<Answer> CompareAsync(FileVersions? known, Func<TextFileContent>? text, CancellationToken cancellation)
    {
        try
        {
            var versions = known ?? await comparison.ReadAsync(cancellation).ConfigureAwait(false);
            var staged = comparison.Newer == ComparedVersion.Staged ? versions.After
                : Staging is null ? null
                : await Staging.ReadStagedAsync(comparison.Path, cancellation).ConfigureAwait(false);
            return Compare(versions, staged, text);
        }
        catch (Exception exception)
        {
            if (!cancellation.IsCancellationRequested)
            {
                logger.LogWarning(exception, "The versions of {Path} could not be read", comparison.Path);
            }

            return new Answer(null, null, exception.Message, null, 0);
        }
    }

    static Answer Compare(FileVersions versions, byte[]? staged, Func<TextFileContent>? text)
    {
        if ((versions.Before?.Length ?? 0) + (versions.After?.Length ?? 0) > MaxBytes)
        {
            return new Answer(versions, null, "The file is too large to compare.", null, 0);
        }

        var after = text?.Invoke() ?? TextFile.Decode(versions.After ?? []);
        if (Decode(versions.Before).Contains('\0') || after.Text.Contains('\0'))
        {
            return new Answer(versions, null, "The file is binary.", null, 0);
        }

        var changes = TextChanges.Create(versions.Before, staged, after);
        return new Answer(versions, DiffContent.Create(changes),
            changes.Hunks.Count > 0 ? null : "Both versions have the same lines.", null, 0);
    }

    static string Decode(byte[]? bytes) => bytes is null ? string.Empty : TextFile.Decode(bytes).Text;

    static bool Same(byte[]? left, byte[]? right) =>
        left is null || right is null ? left == right : left.AsSpan().SequenceEqual(right);

    void Apply(Answer finished)
    {
        if (finished.Versions is null)
        {
            Message = finished.Message;
            return;
        }

        // The lines of an older text would sit on wrong rows; the next comparison replaces them.
        var isFirst = shown is null;
        if (!ReferenceEquals(finished.Source, working)
            || (working is not null && finished.Version != After.Document.Version))
        {
            shown = finished.Versions;
            Message = note;
            return;
        }

        var folded = isFirst || Content is null ? null : FoldedLines();
        if (isFirst || !Same(shown?.Before, finished.Versions.Before))
        {
            Before.Text = finished.Content is null ? string.Empty : Decode(finished.Versions.Before);
        }

        if (working is null && (isFirst || !Same(shown?.After, finished.Versions.After)))
        {
            After.Text = finished.Content is null ? string.Empty : Decode(finished.Versions.After);
        }

        (shown, Content, Message, note) = (finished.Versions, finished.Content, finished.Message, finished.Message);
        comparedVersion = After.Document.Version;
        MarkLines();
        Fold(folded is null ? static _ => true
            : range => folded.Any(line => line >= range.StartLine && line < range.EndLine));
        if (isFirst && Content is { Changes.Hunks: [var first, ..] })
        {
            FollowFile();
            After.GoTo(first.AfterStart, 0);
        }
    }

    void MarkLines()
    {
        Before.Gaps = Content?.BeforeGaps ?? [];
        After.Gaps = Content?.AfterGaps ?? [];
        After.Changes.Set(Content is null ? [] : ChangeMarks.Runs(Content.Changes.Hunks));
    }

    // The first lines of the regions that are folded now, which moved along with the edits since the last comparison.
    List<int> FoldedLines() => [.. Enumerable.Range(0, After.Document.Buffer.LineCount).Where(After.IsFolded)];

    void Fold(Func<FoldingRange, bool> isFolded)
    {
        var unchanged = Content is null || showsAll ? [] : Content.Unchanged;
        Before.Fold([.. unchanged.Select(static range => range.Before)]);
        After.Fold([.. unchanged.Select(static range => range.After)]);
        foreach (var range in unchanged.Where(range => !isFolded(range.After)))
        {
            Before.ToggleFold(range.Before.StartLine);
            After.ToggleFold(range.After.StartLine);
        }
    }
}

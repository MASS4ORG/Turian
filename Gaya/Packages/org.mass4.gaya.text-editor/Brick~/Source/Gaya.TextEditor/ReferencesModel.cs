namespace Gaya.TextEditor;

/// <summary>One place of a file with the text of its line.</summary>
/// <param name="Line">The 1-based line.</param>
/// <param name="Column">The 1-based column.</param>
/// <param name="Preview">The trimmed text of the line, empty when it could not be read.</param>
public sealed record ReferenceEntry(int Line, int Column, string Preview);

/// <summary>The places of one file, in the order they appear in it.</summary>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Label">The path shown, relative to the workspace when the file is inside it.</param>
/// <param name="Entries">The places, by line and column.</param>
public sealed record ReferenceGroup(string Path, string Label, IReadOnlyList<ReferenceEntry> Entries);

/// <summary>
/// What the References panel shows: the published result grouped by file, with the text of each line taken from the
/// open document when the file is open and from disk otherwise. Call <see cref="Update"/> on the UI thread each frame.
/// </summary>
/// <param name="results">Where results are published.</param>
/// <param name="documents">The open documents, whose unsaved text previews win over the files on disk.</param>
/// <param name="workspace">The workspace whose root the file labels are relative to, or null for full paths.</param>
public sealed class ReferencesModel(
    ReferenceResults results, OpenTextDocuments documents, IWorkspaceContext? workspace = null)
{
    const int MaxPreviewLength = 240;
    const long MaxFileBytes = 8L * 1024 * 1024;

    volatile IReadOnlyList<ReferenceGroup> groups = [];
    volatile ReferenceSet? loaded;
    volatile Task building = Task.CompletedTask;

    /// <summary>The result being shown, or null when there is none.</summary>
    public ReferenceSet? Set => loaded;

    /// <summary>The result grouped by file; empty while the previews are being read.</summary>
    public IReadOnlyList<ReferenceGroup> Groups => groups;

    /// <summary>Whether the previews of the current result are still being read.</summary>
    public bool IsLoading => !building.IsCompleted;

    /// <summary>Completes once the previews of the current result are ready.</summary>
    public Task Ready => building;

    /// <summary>Picks up a newly published result: the open buffers are captured here and the files are read in the
    /// background.</summary>
    public void Update()
    {
        var set = results.Current;
        if (ReferenceEquals(set, loaded))
        {
            return;
        }

        loaded = set;
        groups = [];
        if (set is null)
        {
            building = Task.CompletedTask;
            return;
        }

        var open = new Dictionary<string, ITextBuffer>(StringComparer.Ordinal);
        foreach (var path in set.Locations.Select(static location => location.Path).Distinct())
        {
            if (documents.FindByPath(path) is { } document)
            {
                open[path] = document.State.Document.Buffer;
            }
        }

        var root = workspace?.RootPath;
        building = Task.Run(() => Publish(set, Build(set, open, root)));
    }

    void Publish(ReferenceSet set, IReadOnlyList<ReferenceGroup> built)
    {
        if (ReferenceEquals(loaded, set))
        {
            groups = built;
        }
    }

    static List<ReferenceGroup> Build(ReferenceSet set, Dictionary<string, ITextBuffer> open, string? root)
    {
        var built = new List<ReferenceGroup>();
        foreach (var file in set.Locations.GroupBy(static location => location.Path, StringComparer.Ordinal)
                     .OrderBy(file => SourcePaths.Label(file.Key, root), StringComparer.OrdinalIgnoreCase))
        {
            var lines = open.TryGetValue(file.Key, out var buffer) ? null : ReadLines(file.Key);
            var entries = file.OrderBy(static location => location.Line).ThenBy(static location => location.Column)
                .Distinct().Select(location => new ReferenceEntry(location.Line, location.Column,
                    Preview(buffer, lines, location.Line)))
                .ToList();
            built.Add(new ReferenceGroup(file.Key, SourcePaths.Label(file.Key, root), entries));
        }

        return built;
    }

    static string Preview(ITextBuffer? buffer, string[]? lines, int line)
    {
        var index = line - 1;
        string? text = null;
        if (buffer is not null && index >= 0 && index < buffer.LineCount)
        {
            text = buffer.Line(index);
        }
        else if (lines is not null && index >= 0 && index < lines.Length)
        {
            text = lines[index];
        }

        var trimmed = text?.Trim() ?? string.Empty;
        return trimmed.Length > MaxPreviewLength ? trimmed[..MaxPreviewLength] : trimmed;
    }

    static string[]? ReadLines(string path)
    {
        try
        {
            return new FileInfo(path).Length > MaxFileBytes ? null : File.ReadAllLines(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

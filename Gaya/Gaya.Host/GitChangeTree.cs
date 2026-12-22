namespace Gaya.Host;

/// <summary>The tabs of the Source Control panel.</summary>
public enum GitTab
{
    /// <summary>The changed files and the commit box.</summary>
    Changes,

    /// <summary>The commits.</summary>
    History,
}

/// <summary>How the Source Control panel divides the changed files.</summary>
public enum GitGrouping
{
    /// <summary>One list; only conflicts are kept apart.</summary>
    None,

    /// <summary>What the next commit takes and what it leaves out; a partly staged file is in both.</summary>
    Staging,

    /// <summary>Files the repository holds and new ones.</summary>
    Tracking,
}

/// <summary>One row of the Source Control panel: a file, a folder or the heading of a group.</summary>
/// <param name="Id">Identifies the row between two reads of the status.</param>
/// <param name="Label">The text of the row.</param>
/// <param name="Depth">How deep the row is nested.</param>
/// <param name="Changes">The changes of the file, or of everything below the row.</param>
/// <param name="Lines">The changed lines, or null when none were counted.</param>
/// <param name="Path">The file's path relative to the repository root; null for a folder or heading.</param>
/// <param name="Kind">What happened to the file.</param>
/// <param name="Diff">What the row shows when it is opened; null for a folder or heading.</param>
/// <param name="IsFolder">Whether the row is a folder.</param>
public sealed record GitChangeRow(string Id, string Label, int Depth, IReadOnlyList<GitChange> Changes, GitLines? Lines,
    string? Path = null, GitChangeKind Kind = GitChangeKind.Modified, GitDiffTarget? Diff = null, bool IsFolder = false)
{
    /// <summary>How much of the row is staged.</summary>
    public GitStaging Staging => GitFile.StagingOf(Changes);
}

/// <summary>Arranges a status as the rows of the Source Control panel.</summary>
public static class GitChangeTree
{
    sealed record Entry(string Path, string? OriginalPath, GitChangeKind Kind, GitDiffSource Source,
        IReadOnlyList<GitChange> Changes, GitLines? Lines);

    sealed record Section(string Id, string Title, List<Entry> Entries);

    /// <summary>Builds the rows; headings appear only when there is more than one group or the user asked for groups.</summary>
    /// <param name="status">The status.</param>
    /// <param name="grouping">How files are divided.</param>
    /// <param name="folders">Whether files are listed under their folders instead of as one flat list.</param>
    /// <param name="translate">Translates the headings.</param>
    /// <returns>The rows, parents before their children.</returns>
    public static IReadOnlyList<GitChangeRow> Build(GitStatus status, GitGrouping grouping, bool folders,
        Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(translate);

        var sections = Sections(status, grouping, translate).FindAll(static section => section.Entries.Count > 0);
        var headings = grouping != GitGrouping.None || sections.Count > 1;
        List<GitChangeRow> rows = [];
        foreach (var section in sections)
        {
            if (headings)
            {
                rows.Add(new GitChangeRow(section.Id, $"{section.Title} ({section.Entries.Count})", 0,
                    ChangesOf(section.Entries), Sum(section.Entries)));
            }

            var depth = headings ? 1 : 0;
            if (folders)
            {
                AddFolder(rows, section, section.Entries, 0, depth);
            }
            else
            {
                rows.AddRange(section.Entries.Select(entry => FileRow(section, entry, FlatLabel(entry.Path), depth)));
            }
        }

        return rows;
    }

    static List<Section> Sections(GitStatus status, GitGrouping grouping, Func<string, string> translate)
    {
        var counts = status.Lines ?? GitLineCounts.Empty;
        var files = GitFile.From(status);
        var whole = files.Where(static file => file.Kind != GitChangeKind.Conflicted).Select(file => new Entry(file.Path,
            file.OriginalPath, file.Kind, GitDiffSource.Uncommitted, file.Changes, Find(counts.Uncommitted, file.Path)))
            .ToList();
        List<Section> sections = [new("conflicts", translate(L("Merge Conflicts")),
            [.. files.Where(static file => file.Kind == GitChangeKind.Conflicted).Select(file => new Entry(file.Path, null,
                file.Kind, GitDiffSource.Uncommitted, file.Changes, Find(counts.Uncommitted, file.Path)))])];
        switch (grouping)
        {
            case GitGrouping.Staging:
                sections.Add(new Section("staged", translate(L("Staged")), Areas(files, GitDiffSource.Staged,
                    counts.Staged, static area => area == GitArea.Staged)));
                sections.Add(new Section("unstaged", translate(L("Unstaged")), Areas(files, GitDiffSource.Unstaged,
                    counts.Unstaged, static area => area is GitArea.Unstaged or GitArea.Untracked)));
                break;
            case GitGrouping.Tracking:
                sections.Add(new Section("tracked", translate(L("Tracked")),
                    whole.FindAll(static entry => entry.Changes.Any(static change => change.Area != GitArea.Untracked))));
                sections.Add(new Section("untracked", translate(L("Untracked")),
                    whole.FindAll(static entry => entry.Changes.All(static change => change.Area == GitArea.Untracked))));
                break;
            default:
                sections.Add(new Section("changes", translate(L("Changes")), whole));
                break;
        }

        return sections;
    }

    static List<Entry> Areas(IReadOnlyList<GitFile> files, GitDiffSource source,
        IReadOnlyDictionary<string, GitLines> counts, Func<GitArea, bool> inside) =>
        [.. files.SelectMany(static file => file.Changes).Where(change => inside(change.Area)).Select(change =>
            new Entry(change.Path, change.Kind == GitChangeKind.Renamed ? change.OriginalPath : null, change.Kind, source,
                [change], Find(counts, change.Path)))];

    // The entries share the first `skip` characters of their paths; subfolders come before files.
    static void AddFolder(List<GitChangeRow> rows, Section section, List<Entry> entries, int skip, int depth)
    {
        foreach (var group in entries.Where(entry => entry.Path.IndexOf('/', skip) >= 0)
                     .GroupBy(entry => entry.Path[..entry.Path.IndexOf('/', skip)], StringComparer.Ordinal))
        {
            List<Entry> inside = [.. group];
            rows.Add(new GitChangeRow($"{section.Id}/{group.Key}/", group.Key[skip..], depth, ChangesOf(inside),
                Sum(inside), IsFolder: true));
            AddFolder(rows, section, inside, group.Key.Length + 1, depth + 1);
        }

        rows.AddRange(entries.Where(entry => entry.Path.IndexOf('/', skip) < 0)
            .Select(entry => FileRow(section, entry, entry.Path[skip..], depth)));
    }

    static GitChangeRow FileRow(Section section, Entry entry, string label, int depth) => new(
        $"{section.Id}/{entry.Path}", label, depth, entry.Changes, entry.Lines, entry.Path, entry.Kind,
        new GitDiffTarget(entry.Source, entry.Path, entry.OriginalPath));

    static string FlatLabel(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : $"{path[(slash + 1)..]}  {path[..slash]}";
    }

    static List<GitChange> ChangesOf(List<Entry> entries) => [.. entries.SelectMany(static entry => entry.Changes)];

    static GitLines? Sum(List<Entry> entries) => entries.Exists(static entry => entry.Lines is not null)
        ? entries.Aggregate(default(GitLines), static (sum, entry) => sum + (entry.Lines ?? default)) : null;

    static GitLines? Find(IReadOnlyDictionary<string, GitLines> counts, string path) =>
        counts.TryGetValue(path, out var lines) ? lines : null;
}

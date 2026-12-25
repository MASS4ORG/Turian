namespace Gaya.TextEditor;

/// <summary>
/// The problems the newest build, run or test printed, by file. Call <see cref="Update"/> on the UI thread each frame;
/// it reads only the lines printed since the last call.
/// </summary>
/// <param name="runs">The task runs of the host, or null when it runs no tasks.</param>
/// <param name="workspace">The workspace whose root the labels and, lacking a working folder, relative paths start
/// from.</param>
// shortcut: a watch task that never ends keeps every distinct problem it ever printed, drop those of an earlier
// rebuild when tasks report where one starts.
public sealed class BuildProblems(ITaskRuns? runs = null, IWorkspaceContext? workspace = null)
{
    readonly List<(ITaskRun Run, long Next)> followed = [];

    // A build repeats its errors in the summary and once per target framework.
    readonly HashSet<(string Path, Problem Problem)> found = [];

    /// <summary>The files with problems, by label.</summary>
    public IReadOnlyList<ProblemGroup> Groups { get; private set; } = [];

    /// <summary>The counts of every file in <see cref="Groups"/>.</summary>
    public ProblemCounts Counts { get; private set; }

    /// <summary>Changes whenever <see cref="Groups"/> does.</summary>
    public int Version { get; private set; }

    /// <summary>Reads what the runs printed since the last call; other runs than before start an empty list.</summary>
    public void Update()
    {
        var latest = runs?.Latest ?? [];
        var changed = !Follows(latest);
        if (changed)
        {
            followed.Clear();
            followed.AddRange(latest.Select(static run => (run, 0L)));
            found.Clear();
        }

        for (var i = 0; i < followed.Count; i++)
        {
            changed |= Read(i);
        }

        if (!changed)
        {
            return;
        }

        Groups = ProblemGroup.From(found.GroupBy(static entry => entry.Path,
                StringComparer.FromComparison(SourcePaths.Comparison))
            .Select(static file => KeyValuePair.Create<string, IReadOnlyList<Problem>>(file.Key,
                [.. file.Select(static entry => entry.Problem)])), workspace?.RootPath);
        Counts = ProblemCounts.Of(Groups.SelectMany(static group => group.Problems));
        Version++;
    }

    bool Follows(IReadOnlyList<ITaskRun> latest)
    {
        if (latest.Count != followed.Count)
        {
            return false;
        }

        for (var i = 0; i < latest.Count; i++)
        {
            if (!ReferenceEquals(latest[i], followed[i].Run))
            {
                return false;
            }
        }

        return true;
    }

    // Whether the run printed a problem that was not listed yet.
    bool Read(int index)
    {
        var (run, from) = followed[index];
        var lines = run.ReadLines(from, out var next);
        followed[index] = (run, next);
        var added = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var directory = run.Definition.Launch.WorkingDirectory ?? workspace?.RootPath;
            if (BuildOutputParser.Parse(lines[i], directory) is { } entry)
            {
                added |= found.Add(entry);
            }
        }

        return added;
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Gaya.TextEditor;

/// <summary>What the problems are listed under.</summary>
public enum ProblemGrouping
{
    /// <summary>The file they are in.</summary>
    File,

    /// <summary>The rule that reports them.</summary>
    Problem,
}

/// <summary>Which problems are listed and how.</summary>
/// <param name="Errors">Whether errors are listed.</param>
/// <param name="Warnings">Whether warnings are listed.</param>
/// <param name="Suggestions">Whether suggestions are listed.</param>
/// <param name="GroupBy">What they are listed under.</param>
/// <param name="TreeView">Whether files are listed under their folders.</param>
/// <param name="BySeverity">Whether rules are listed under their severity.</param>
public sealed record ProblemsViewOptions(bool Errors = true, bool Warnings = true, bool Suggestions = true,
    ProblemGrouping GroupBy = ProblemGrouping.File, bool TreeView = false, bool BySeverity = false);

/// <summary>A problem and the file it is in.</summary>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Label">The path shown, relative to the workspace when the file is inside it.</param>
/// <param name="Problem">The problem.</param>
public sealed record ProblemEntry(string Path, string Label, Problem Problem);

/// <summary>A row of the list: a group, or a problem when <see cref="Entry"/> is set.</summary>
/// <param name="Id">A key made of the content, so folding and selection survive a refresh.</param>
/// <param name="Label">The text of the row.</param>
/// <param name="Detail">The dimmed text after it, or null.</param>
/// <param name="Depth">The nesting level.</param>
/// <param name="HasChildren">Whether rows are listed under it.</param>
/// <param name="Severity">The severity its icon shows, or null.</param>
/// <param name="Entry">The problem, or null for a group.</param>
public sealed record ProblemRow(string Id, string Label, string? Detail, int Depth, bool HasChildren,
    DiagnosticSeverity? Severity = null, ProblemEntry? Entry = null);

/// <summary>Turns the problems of files into the rows of the list.</summary>
public static partial class ProblemsView
{
    // A quoted name; an apostrophe inside a word, as in doesn't, is not a quote.
    [GeneratedRegex("""(?<!\w)'[^']*'(?!\w)|"[^"]*" """, RegexOptions.IgnorePatternWhitespace)]
    static partial Regex Quoted { get; }

    /// <summary>Filters, groups and orders.</summary>
    /// <param name="files">The files with their problems.</param>
    /// <param name="options">Which problems are listed and how.</param>
    /// <returns>The rows, parents before their children.</returns>
    public static IReadOnlyList<ProblemRow> Build(IReadOnlyList<ProblemGroup> files, ProblemsViewOptions options)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(options);
        var entries = files.SelectMany(static file => file.Problems.Select(problem =>
                new ProblemEntry(file.Path, file.Label.Replace('\\', '/'), problem)))
            .Where(entry => Shows(options, entry.Problem.Severity))
            .ToList();
        var rows = new List<ProblemRow>(entries.Count);
        if (options.GroupBy == ProblemGrouping.File)
        {
            Files(rows, entries, options.TreeView, "file", 0, static entry => Place(entry, column: false));
        }
        else if (options.BySeverity)
        {
            Severities(rows, entries, options.TreeView);
        }
        else
        {
            Rules(rows, entries, options.TreeView, "rule", 0);
        }

        return rows;
    }

    static bool Shows(ProblemsViewOptions options, DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => options.Errors,
        DiagnosticSeverity.Warning => options.Warnings,
        _ => options.Suggestions,
    };

    static (string Label, string? Detail) Place(ProblemEntry entry, bool column) => column
        ? (string.Create(CultureInfo.InvariantCulture, $"{entry.Problem.Line}:{entry.Problem.Column}"), null)
        : (entry.Problem.Message, string.Create(CultureInfo.InvariantCulture, $":{entry.Problem.Line}"));

    static string CountText(IEnumerable<ProblemEntry> entries)
    {
        var counts = ProblemCounts.Of(entries.Select(static entry => entry.Problem));
        return string.Join(", ", new[]
        {
            Count(counts.Errors, "error"), Count(counts.Warnings, "warning"),
            Count(counts.Suggestions, "suggestion"),
        }.Where(static text => text.Length > 0));
    }

    static string Count(int count, string noun) => count == 0 ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    static void Severities(List<ProblemRow> rows, List<ProblemEntry> entries, bool tree)
    {
        foreach (var severity in entries.GroupBy(static entry => entry.Problem.Severity)
                     .OrderByDescending(static group => group.Key))
        {
            var title = severity.Key switch
            {
                DiagnosticSeverity.Error => "Errors",
                DiagnosticSeverity.Warning => "Warnings",
                _ => "Suggestions",
            };
            var id = "severity:" + title;
            rows.Add(new ProblemRow(id, title, Count(severity.Count(), "problem"), 0, true, severity.Key));
            Rules(rows, [.. severity], tree, id, 1);
        }
    }

    static void Rules(List<ProblemRow> rows, List<ProblemEntry> entries, bool tree, string scope, int depth)
    {
        var rules = entries
            .GroupBy(static entry => entry.Problem.Code.Length > 0 ? entry.Problem.Code : entry.Problem.Message,
                StringComparer.Ordinal)
            .Select(static rule => (rule.Key, Entries: rule.ToList(), Title: TitleOf([.. rule]),
                Severity: rule.Max(static entry => entry.Problem.Severity)))
            .OrderByDescending(static rule => rule.Severity)
            .ThenBy(static rule => rule.Title, StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            var id = $"{scope}/rule:{rule.Key}";
            var code = rule.Entries[0].Problem.Code;
            var count = Count(rule.Entries.Count, "problem");
            var detail = code.Length == 0 || code == rule.Title ? count : $"{code}  {count}";
            rows.Add(new ProblemRow(id, rule.Title, detail, depth, true, rule.Severity));
            var same = rule.Entries.TrueForAll(entry => entry.Problem.Message == rule.Title);
            Files(rows, rule.Entries, tree, id, depth + 1,
                entry => (Place(entry, column: true).Label, same ? null : entry.Problem.Message));
        }
    }

    // The message the problems of a rule share, with the quoted names that differ left out.
    static string TitleOf(IReadOnlyList<ProblemEntry> entries)
    {
        var first = entries[0].Problem.Message;
        var shape = Quoted.Replace(first, "\0");
        if (entries.Any(entry => Quoted.Replace(entry.Problem.Message, "\0") != shape))
        {
            return entries[0].Problem.Code;
        }

        var names = entries.Select(static entry => Quoted.Matches(entry.Problem.Message)).ToList();
        var index = -1;
        return Quoted.Replace(first, match =>
        {
            index++;
            return names.TrueForAll(other => other[index].Value == match.Value)
                ? match.Value
                : $"{match.Value[0]}…{match.Value[0]}";
        });
    }

    static void Files(List<ProblemRow> rows, IReadOnlyList<ProblemEntry> entries, bool tree, string scope, int depth,
        Func<ProblemEntry, (string Label, string? Detail)> text)
    {
        var files = entries.GroupBy(static entry => entry.Path, StringComparer.FromComparison(SourcePaths.Comparison))
            .Select(static file => file.ToList())
            .OrderBy(file => tree ? file[0].Label : Path.GetFileName(file[0].Label), StringComparer.OrdinalIgnoreCase)
            .ThenBy(static file => file[0].Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (tree)
        {
            Folder(rows, files, string.Empty, scope, depth, text);
            return;
        }

        foreach (var file in files)
        {
            var folder = Path.GetDirectoryName(file[0].Label)?.Replace('\\', '/');
            var detail = string.IsNullOrEmpty(folder) ? CountText(file) : $"{folder}  {CountText(file)}";
            File(rows, file, detail, scope, depth, text);
        }
    }

    // The folders directly under a prefix, a chain of only children joined, then the files directly in it.
    static void Folder(List<ProblemRow> rows, IReadOnlyList<List<ProblemEntry>> files, string prefix, string scope,
        int depth, Func<ProblemEntry, (string Label, string? Detail)> text)
    {
        var folders = files.Where(file => NextFolder(file, prefix) >= 0)
            .GroupBy(file => file[0].Label[..(NextFolder(file, prefix) + 1)],
                StringComparer.FromComparison(SourcePaths.Comparison))
            .OrderBy(static folder => folder.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            var inside = folder.ToList();
            var path = Chain(inside, folder.Key);
            var id = $"{scope}/folder:{path}";
            var name = path[prefix.Length..].TrimEnd('/');
            rows.Add(new ProblemRow(id, name, CountText(inside.SelectMany(static file => file)), depth, true));
            Folder(rows, inside, path, scope, depth + 1, text);
        }

        foreach (var file in files.Where(file => NextFolder(file, prefix) < 0))
        {
            File(rows, file, CountText(file), scope, depth, text);
        }
    }

    // Where the folder after the prefix ends; the leading slash of a path outside the workspace is not one.
    static int NextFolder(List<ProblemEntry> file, string prefix) =>
        file[0].Label.IndexOf('/', Math.Max(prefix.Length, 1));

    // Goes down while every file is in the same next folder.
    static string Chain(IReadOnlyList<List<ProblemEntry>> files, string path)
    {
        while (true)
        {
            var next = files[0][0].Label.IndexOf('/', path.Length);
            if (next < 0)
            {
                return path;
            }

            var deeper = files[0][0].Label[..(next + 1)];
            if (!files.All(file => file[0].Label.StartsWith(deeper, SourcePaths.Comparison)))
            {
                return path;
            }

            path = deeper;
        }
    }

    static void File(List<ProblemRow> rows, IReadOnlyList<ProblemEntry> file, string detail, string scope, int depth,
        Func<ProblemEntry, (string Label, string? Detail)> text)
    {
        var id = $"{scope}/file:{file[0].Path}";
        rows.Add(new ProblemRow(id, Path.GetFileName(file[0].Label), detail, depth, true));
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in file.OrderByDescending(static entry => entry.Problem.Severity)
                     .ThenBy(static entry => entry.Problem.Line)
                     .ThenBy(static entry => entry.Problem.Column))
        {
            var problem = entry.Problem;
            var key = string.Create(CultureInfo.InvariantCulture,
                $"{id}/{problem.Line}:{problem.Column}:{problem.Code}:{problem.Message}");
            seen[key] = seen.GetValueOrDefault(key) + 1;
            var (label, after) = text(entry);
            rows.Add(new ProblemRow(seen[key] > 1 ? $"{key}#{seen[key]}" : key, label, after, depth + 1, false,
                problem.Severity, entry));
        }
    }
}

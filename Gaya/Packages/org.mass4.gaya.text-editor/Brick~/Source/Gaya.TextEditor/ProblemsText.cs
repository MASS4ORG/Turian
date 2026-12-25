using System.Globalization;

namespace Gaya.TextEditor;

/// <summary>The problems as text to paste elsewhere.</summary>
public static class ProblemsText
{
    /// <summary>The problems the selected rows stand for, a group standing for all below it, each once.</summary>
    /// <param name="rows">All rows of the list.</param>
    /// <param name="selected">The ids of the selected rows.</param>
    /// <returns>The problems in list order.</returns>
    public static IReadOnlyList<ProblemEntry> Entries(IReadOnlyList<ProblemRow> rows, IReadOnlyList<string> selected)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(selected);
        var ids = selected.ToHashSet(StringComparer.Ordinal);
        var entries = new List<ProblemEntry>();
        var below = int.MaxValue;
        foreach (var row in rows)
        {
            if (row.Depth <= below)
            {
                below = ids.Contains(row.Id) ? row.Depth : int.MaxValue;
            }

            if (row.Entry is { } entry && (row.Depth > below || ids.Contains(row.Id)))
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>One line per problem, such as <c>src/a.cs(12,5): warning CS0168: message</c>.</summary>
    /// <param name="entries">The problems.</param>
    /// <returns>The lines.</returns>
    public static string Format(IEnumerable<ProblemEntry> entries) =>
        string.Join(Environment.NewLine, entries.Select(static entry =>
        {
            var problem = entry.Problem;
            var severity = problem.Severity switch
            {
                DiagnosticSeverity.Error => "error",
                DiagnosticSeverity.Warning => "warning",
                _ => "info",
            };
            var code = problem.Code.Length == 0 ? string.Empty : " " + problem.Code;
            return string.Create(CultureInfo.InvariantCulture,
                $"{entry.Label}({problem.Line},{problem.Column}): {severity}{code}: {problem.Message}");
        }));
}

namespace Gaya.TextEditor;

/// <summary>What a search in files looks for and where.</summary>
/// <param name="Text">The text or pattern searched for.</param>
/// <param name="MatchCase">Whether letter case must match.</param>
/// <param name="WholeWord">Whether a match must be a whole identifier.</param>
/// <param name="UseRegex">Whether <paramref name="Text"/> is a regular expression.</param>
/// <param name="Include">The globs of the files to search, separated by commas; empty for all.</param>
/// <param name="Exclude">The globs of the files to leave out, separated by commas.</param>
public sealed record SearchQuery(string Text, bool MatchCase = false, bool WholeWord = false, bool UseRegex = false,
    string Include = "", string Exclude = "")
{
    /// <summary>Makes an editor's find query look for the same text.</summary>
    internal void CopyTo(FindState find) =>
        (find.Query, find.MatchCase, find.WholeWord, find.UseRegex) = (Text, MatchCase, WholeWord, UseRegex);
}

/// <summary>
/// The files a search looks at, from comma-separated globs. A glob that matches a folder stands for every file below
/// it, and one without a <c>/</c> matches a name at any depth.
/// </summary>
sealed class SearchFilter
{
    readonly GlobPattern[] include;
    readonly GlobPattern[] exclude;

    /// <summary>Compiles the globs of a query.</summary>
    /// <exception cref="ArgumentException">A glob cannot be compiled.</exception>
    public SearchFilter(string include, string exclude) => (this.include, this.exclude) = (Parse(include), Parse(exclude));

    /// <summary>Whether to search a file.</summary>
    /// <param name="path">Its path relative to the searched folder.</param>
    public bool Accepts(string path) =>
        (include.Length == 0 || Matches(include, path)) && !Matches(exclude, path);

    static bool Matches(GlobPattern[] patterns, string path)
    {
        if (patterns.Length == 0)
        {
            return false;
        }

        for (var part = path; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
        {
            if (Array.Exists(patterns, pattern => pattern.IsMatch(part)))
            {
                return true;
            }
        }

        return false;
    }

    static GlobPattern[] Parse(string list) =>
        [.. Split(list).Select(static glob => glob.Trim().Replace('\\', '/').TrimEnd('/'))
            .Select(static glob => glob.StartsWith("./", StringComparison.Ordinal) ? glob[2..] : glob)
            .Where(static glob => glob.Length > 0)
            .Select(static glob => GlobPattern.Parse(glob, SourcePaths.Comparison == StringComparison.OrdinalIgnoreCase)
                ?? throw new ArgumentException($"'{glob}' is not a valid file pattern."))];

    // A comma inside braces separates the alternatives of one glob.
    static IEnumerable<string> Split(string list)
    {
        var (start, depth) = (0, 0);
        for (var i = 0; i < list.Length; i++)
        {
            depth = Math.Max(0, depth + (list[i] switch { '{' => 1, '}' => -1, _ => 0 }));
            if (list[i] == ',' && depth == 0)
            {
                yield return list[start..i];
                start = i + 1;
            }
        }

        yield return list[start..];
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Gaya.Host;

/// <summary>A source location named in a line of task output, such as <c>Program.cs(12,5)</c> or <c>Program.cs:12:5</c>.</summary>
/// <param name="Start">Index of the first character of the location in the line.</param>
/// <param name="Length">Number of characters the location covers.</param>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Line">The 1-based line.</param>
/// <param name="Column">The 1-based column, or 0 when the output names none.</param>
public sealed record TaskOutputLink(int Start, int Length, string Path, int Line, int Column);

/// <summary>One line of a task's output: its text without terminal escapes and the places it points at.</summary>
/// <param name="Text">The text.</param>
/// <param name="IsError">Whether the line came from the process's error stream.</param>
/// <param name="Links">The source locations in the text, in order and not overlapping.</param>
public sealed record TaskOutputLine(string Text, bool IsError, IReadOnlyList<TaskOutputLink> Links);

/// <summary>Turns the raw text of a process into display lines: removes terminal escapes and finds source locations.</summary>
public static partial class TaskOutputText
{
    // Rooted paths may hold spaces; anything else ends at the first space. Both end in a file extension.
    const string RootedUnixPath = @"(?<path>/[^<>:""|?*\r\n()]*?\.[A-Za-z]\w*)";
    const string FilePath = @"(?<path>[A-Za-z]:[\\/][^<>:""|?*\r\n()]*?\.[A-Za-z]\w*|[^\s<>:""|?*()\[\]]*\.[A-Za-z]\w*)";
    const string NotInsideAWord = @"(?<![\w/\\.:\-])";
    const string InParentheses = @"\((?<line>\d+)(?:,(?<col>\d+))?(?:,\d+(?:,\d+)?)?\)";
    const string AfterColon = @":(?:line )?(?<line>\d+)(?::(?<col>\d+))?";

    /// <summary>Removes colour and cursor escapes, and the text a carriage return overwrote.</summary>
    /// <param name="text">The raw line.</param>
    /// <returns>The text a person would read.</returns>
    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var cleaned = Escapes().Replace(text, string.Empty);
        var overwrite = cleaned.LastIndexOf('\r');
        if (overwrite >= 0 && overwrite < cleaned.Length - 1)
        {
            cleaned = cleaned[(overwrite + 1)..];
        }

        return cleaned.TrimEnd('\r');
    }

    /// <summary>Finds the existing files a line points at, as MSBuild, csc, stack traces and most compilers print them.</summary>
    /// <param name="text">The cleaned line.</param>
    /// <param name="baseDirectory">What a relative path is relative to, or null to ignore relative paths.</param>
    /// <param name="exists">Tells whether a file exists; the file system when null.</param>
    /// <returns>The locations in order; a path that is not a file is left out.</returns>
    public static IReadOnlyList<TaskOutputLink> Links(string text, string? baseDirectory, Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length < 5)
        {
            return [];
        }

        exists ??= File.Exists;
        List<TaskOutputLink> links = [];
        foreach (var match in Candidates(text))
        {
            if (Resolve(match.Groups["path"].Value, baseDirectory, exists) is { } path
                && int.TryParse(match.Groups["line"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var line)
                && line > 0
                && !links.Any(other => other.Start < match.Index + match.Length && match.Index < other.Start + other.Length))
            {
                var column = int.TryParse(match.Groups["col"].ValueSpan, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
                links.Add(new TaskOutputLink(match.Index, match.Length, path, line, column));
            }
        }

        links.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        return links;
    }

    // The reading with spaces comes first; when no such file exists, the one that ends at a space still can.
    static IEnumerable<Match> Candidates(string text) => RootedParenthesized().Matches(text)
        .Concat(RootedColon().Matches(text)).Concat(Parenthesized().Matches(text)).Concat(Colon().Matches(text));

    static string? Resolve(string path, string? baseDirectory, Func<string, bool> exists)
    {
        try
        {
            if (!Path.IsPathRooted(path) && baseDirectory is null)
            {
                return null;
            }

            var full = Path.GetFullPath(path, baseDirectory ?? Path.GetPathRoot(path)!);
            return exists(full) ? full : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)|\x1B[@-Z\\-_]")]
    private static partial Regex Escapes();

    [GeneratedRegex(NotInsideAWord + RootedUnixPath + InParentheses)]
    private static partial Regex RootedParenthesized();

    [GeneratedRegex(NotInsideAWord + RootedUnixPath + AfterColon)]
    private static partial Regex RootedColon();

    [GeneratedRegex(NotInsideAWord + FilePath + InParentheses)]
    private static partial Regex Parenthesized();

    [GeneratedRegex(NotInsideAWord + FilePath + AfterColon)]
    private static partial Regex Colon();
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Gaya.TextEditor;

/// <summary>Reads the errors and warnings that compilers and build tools print, one line at a time.</summary>
static partial class BuildOutputParser
{
    const int MaxLineLength = 4_096;

    // MSBuild and TypeScript: path(line,column): error CODE: text. A node of a parallel build prefixes "3>".
    [GeneratedRegex("""^\s*(?:\d+>)?(?<path>[^\s>].*?)\((?<line>\d+)(?:,(?<column>\d+)(?:,\d+,\d+)?)?\)\s*:\s*(?:fatal )?(?<kind>error|warning|info|message)(?:\s+(?<code>[^\s:]+))?\s*:\s*(?<text>.*)$""")]
    static partial Regex Positional { get; }

    // GCC, Clang and Go: path:line:column: error: text. tsc --pretty: path:line:column - error CODE: text.
    [GeneratedRegex("""^\s*(?:\d+>)?(?<path>[^\s>].*?):(?<line>\d+):(?<column>\d+)(?::\s+(?<kind>fatal error|error|warning|note):| - (?<kind>error|warning|info|message)(?:\s+(?<code>TS\d+))?:)\s*(?<text>.*)$""")]
    static partial Regex Colons { get; }

    // MSBuild about a whole project or tool: path : error CODE: text.
    [GeneratedRegex("""^\s*(?:\d+>)?(?<path>[^\s>].*?)\s+:\s*(?:fatal )?(?<kind>error|warning|info|message)(?:\s+(?<code>[^\s:]+))?\s*:\s*(?<text>.*)$""")]
    static partial Regex WholeProject { get; }

    // What MSBuild appends to say which project was building.
    [GeneratedRegex("""\s\[(?<project>[^\[\]]+(?:proj|\.slnx?)(?:::[^\[\]]*)?)\]\s*$""")]
    static partial Regex Project { get; }

    /// <summary>The problem a line of build output reports.</summary>
    /// <param name="line">The line, without terminal escapes.</param>
    /// <param name="baseDirectory">What a relative path starts from when the line names no project.</param>
    /// <returns>The file and the problem, or null when the line reports none.</returns>
    public static (string Path, Problem Problem)? Parse(string line, string? baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Length > MaxLineLength)
        {
            return null;
        }

        var project = Project.Match(line);
        var body = project.Success ? line[..project.Index] : line;
        var projectFile = project.Success ? project.Groups["project"].Value.Split("::")[0] : null;
        var match = Positional.Match(body);
        if (!match.Success)
        {
            match = Colons.Match(body);
        }

        var path = match.Groups["path"].Value;
        if (!match.Success)
        {
            match = WholeProject.Match(body);
            path = IsRooted(match.Groups["path"].Value) ? match.Groups["path"].Value : projectFile ?? string.Empty;
        }

        // A time such as 12:30:15 has the shape of a position but names no file.
        if (!match.Success || path.AsSpan().IndexOfAny('.', '/', '\\') < 0)
        {
            return null;
        }

        var directory = projectFile is null ? null : Path.GetDirectoryName(projectFile);
        return (Resolve(path, string.IsNullOrEmpty(directory) ? baseDirectory : directory), ProblemOf(match));
    }

    static Problem ProblemOf(Match match)
    {
        var severity = match.Groups["kind"].Value switch
        {
            "error" or "fatal error" => DiagnosticSeverity.Error,
            "warning" => DiagnosticSeverity.Warning,
            _ => DiagnosticSeverity.Information,
        };
        return new Problem(severity, match.Groups["text"].Value.Trim(), Number(match, "line"), Number(match, "column"))
        {
            Code = match.Groups["code"].Value,
        };
    }

    static int Number(Match match, string group) =>
        int.TryParse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? Math.Max(1, number)
            : 1;

    // A Windows drive path is rooted on every system, so its output can be read anywhere.
    static bool IsRooted(string path) => Path.IsPathRooted(path) || path is [_, ':', '\\' or '/', ..];

    static string Resolve(string path, string? directory)
    {
        var full = IsRooted(path) ? path : Path.Combine(directory ?? string.Empty, path);
        return Path.IsPathFullyQualified(full) ? Path.GetFullPath(full) : full;
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Gaya.Sdk;

/// <summary>
/// Finds the places a console line points at: source locations as compilers and stack traces print them, existing
/// files and folders, <c>file://</c> and web addresses.
/// </summary>
public static partial class ConsoleLinks
{
    // Longer lines are only searched this far, so hostile output cannot stall the reader.
    const int MaxScanned = 4096;

    // Rooted paths may hold spaces; anything else ends at the first space. Both end in a file extension.
    const string RootedUnixPath = @"(?<path>/[^<>:""|?*\r\n()]*?\.[A-Za-z]\w*)";
    const string FilePath =
        @"(?<path>[A-Za-z]:[\\/][^<>:""|?*\r\n()]*?\.[A-Za-z]\w*|[^\s<>:""|?*()\[\]]*\.[A-Za-z]\w*)";
    const string NotInsideAWord = @"(?<![\w/\\.:\-])";
    const string InParentheses = @"\((?<line>\d+)(?:,(?<col>\d+))?(?:,\d+(?:,\d+)?)?\)";
    const string AfterColon = @":(?:line )?(?<line>\d+)(?::(?<col>\d+))?";

    /// <summary>Finds the links of a line of text.</summary>
    /// <param name="text">The line without terminal escapes.</param>
    /// <param name="baseDirectory">What a relative path is relative to, or null to ignore relative paths.</param>
    /// <param name="exists">Tells whether a file or folder exists; the file system when null.</param>
    /// <returns>The links in order and not overlapping; a path that does not exist is left out.</returns>
    public static IReadOnlyList<ConsoleLink> Find(string text, string? baseDirectory, Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length < 3)
        {
            return [];
        }

        exists ??= static path => File.Exists(path) || Directory.Exists(path);
        var cut = text.Length > MaxScanned;
        var scanned = cut ? text[..MaxScanned] : text;
        List<ConsoleLink> links = [];
        Addresses(scanned, exists, links);
        Locations(scanned, baseDirectory, exists, links);
        BarePaths(scanned, baseDirectory, exists, links);
        if (cut)
        {
            links.RemoveAll(static link => link.Start + link.Length >= MaxScanned);
        }

        links.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        return links;
    }

    static void Add(List<ConsoleLink> links, ConsoleLink link)
    {
        if (!links.Any(other => other.Start < link.Start + link.Length && link.Start < other.Start + other.Length))
        {
            links.Add(link);
        }
    }

    static void Addresses(string text, Func<string, bool> exists, List<ConsoleLink> links)
    {
        foreach (var match in Address().EnumerateMatches(text))
        {
            var found = Trim(text.Substring(match.Index, match.Length));
            var link = found.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                ? FileAddress(match.Index, found, exists)
                : WebAddress(match.Index, found);
            if (link is not null)
            {
                Add(links, link);
            }
        }
    }

    static ConsoleLink? WebAddress(int start, string found) =>
        Uri.TryCreate(found, UriKind.Absolute, out var url) && url.Host.Length > 0
            ? new ConsoleLink(start, found.Length, found, 0, 0)
            : null;

    static ConsoleLink? FileAddress(int start, string found, Func<string, bool> exists)
    {
        var position = TrailingPosition().Match(found);
        var address = position.Success ? found[..position.Index] : found;
        return Uri.TryCreate(address, UriKind.Absolute, out var file) && !IsShare(file.LocalPath)
            && exists(file.LocalPath)
                ? new ConsoleLink(start, found.Length, file.LocalPath, Number(position.Groups["line"]),
                    Number(position.Groups["col"]))
                : null;
    }

    // The reading with spaces comes first; when no such file exists, the one that ends at a space still can.
    static void Locations(string text, string? baseDirectory, Func<string, bool> exists, List<ConsoleLink> links)
    {
        foreach (var pattern in (Regex[])[RootedParenthesized(), RootedColon(), Parenthesized(), Colon()])
        {
            foreach (Match match in pattern.Matches(text))
            {
                var line = Number(match.Groups["line"]);
                if (line > 0 && Resolve(match.Groups["path"].Value, baseDirectory, exists) is { } path)
                {
                    Add(links, new ConsoleLink(match.Index, match.Length, path, line, Number(match.Groups["col"])));
                }
            }
        }
    }

    // shortcut: a path without a line ends at the first space; try longer readings if spaced folders matter.
    static void BarePaths(string text, string? baseDirectory, Func<string, bool> exists, List<ConsoleLink> links)
    {
        foreach (var match in Token().EnumerateMatches(text))
        {
            var start = match.Index;
            var token = text.Substring(start, match.Length);
            var opened = token.Length - token.TrimStart('(', '[', '{').Length;
            token = Trim(token[opened..]);
            if (token.AsSpan().ContainsAny('/', '\\') && token.Any(char.IsLetterOrDigit)
                && Resolve(token, baseDirectory, exists) is { } path)
            {
                Add(links, new ConsoleLink(start + opened, token.Length, path, 0, 0));
            }
        }
    }

    // Punctuation that ends a sentence, and brackets the link did not open, are not part of it.
    static string Trim(string value)
    {
        while (value.Length > 0 && IsTrailing(value))
        {
            value = value[..^1];
        }

        return value;
    }

    static bool IsTrailing(string value)
    {
        var last = value[^1];
        var opening = last switch { ')' => '(', ']' => '[', '}' => '{', _ => '\0' };
        return opening == '\0'
            ? ".,:;!?'\"".Contains(last)
            : value.AsSpan().Count(last) > value.AsSpan().Count(opening);
    }

    static int Number(Group group) =>
        int.TryParse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    // Windows signs in to the server of a share just to look whether a file exists, and printed text is untrusted.
    static bool IsShare(string path) => path.Length > 1 && path[0] is '/' or '\\' && path[1] is '/' or '\\';

    static string? Resolve(string path, string? baseDirectory, Func<string, bool> exists)
    {
        if (IsShare(path))
        {
            return null;
        }

        try
        {
            // A drive path is already absolute, also where the file system would not read it that way.
            if (IsForeignDrivePath(path))
            {
                return exists(path) ? path : null;
            }

            var full = Full(path, baseDirectory);
            return full is not null && exists(full) ? full : null;
        }
        catch (Exception exception) when (exception is ArgumentException or PathTooLongException
                                              or NotSupportedException)
        {
            return null;
        }
    }

    static bool IsForeignDrivePath(string path) => path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':'
        && path[2] is '/' or '\\' && !OperatingSystem.IsWindows();

    // The absolute path, or null for a relative one with nothing to be relative to.
    static string? Full(string path, string? baseDirectory)
    {
        if (path.StartsWith("~/", StringComparison.Ordinal))
        {
            path = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        }

        // On Windows the root of a path such as /x/y has no drive, and only a fully qualified base is accepted.
        return Path.IsPathRooted(path) || baseDirectory is not null
            ? Path.GetFullPath(path, baseDirectory ?? Path.GetFullPath(Path.GetPathRoot(path)!))
            : null;
    }

    [GeneratedRegex(@"\b(?:https?|file)://[^\s<>""'`|]+", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@":(?<line>\d+)(?::(?<col>\d+))?$")]
    private static partial Regex TrailingPosition();

    [GeneratedRegex(@"[^\s""'`<>|=,;*?]+")]
    private static partial Regex Token();

    [GeneratedRegex(NotInsideAWord + RootedUnixPath + InParentheses)]
    private static partial Regex RootedParenthesized();

    [GeneratedRegex(NotInsideAWord + RootedUnixPath + AfterColon)]
    private static partial Regex RootedColon();

    [GeneratedRegex(NotInsideAWord + FilePath + InParentheses)]
    private static partial Regex Parenthesized();

    [GeneratedRegex(NotInsideAWord + FilePath + AfterColon)]
    private static partial Regex Colon();
}

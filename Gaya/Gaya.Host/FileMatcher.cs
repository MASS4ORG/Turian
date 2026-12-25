using System.Globalization;

namespace Gaya.Host;

/// <summary>A file Go to File can offer, with the parts of its path split once.</summary>
/// <param name="Path">The absolute path.</param>
/// <param name="Relative">The path below the workspace folder, with forward slashes.</param>
/// <param name="Name">The file name.</param>
sealed record GoToEntry(string Path, string Relative, string Name)
{
    /// <summary>The entry of a file of a workspace folder.</summary>
    public static GoToEntry Of(string root, string path)
    {
        var relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
        return new(path, relative, relative[(relative.LastIndexOf('/') + 1)..]);
    }

    /// <summary>The folder below the workspace folder, empty at its root.</summary>
    public string Folder => Relative.Length > Name.Length ? Relative[..^(Name.Length + 1)] : string.Empty;
}

/// <summary>What was typed in Go to File: the text to match and the position to open at, 0 for none.</summary>
readonly record struct FileQuery(string Text, int Line, int Column)
{
    /// <summary>Splits a trailing <c>:line</c> or <c>:line:column</c> off the text.</summary>
    public static FileQuery Parse(string query)
    {
        var text = query.Trim();
        int line = 0, column = 0;
        while (column == 0 && text.LastIndexOf(':') is var colon and >= 0)
        {
            var digits = text[(colon + 1)..];
            if (digits.Length > 0 && !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                break;
            }

            _ = int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number);
            text = text[..colon];
            (line, column) = (number, line);
        }

        return new(text.Replace('\\', '/'), line, column);
    }
}

/// <summary>
/// Ranks files by how their name, or their relative path when the query holds a slash, matches: exact, prefix,
/// substring, word initials, then letters in order; shorter paths first within a rank.
/// </summary>
static class FileMatcher
{
    /// <summary>The most files a match returns.</summary>
    public const int Limit = 100;

    /// <summary>The best matches, best first; without a query, the files as they are.</summary>
    public static IReadOnlyList<GoToEntry> Match(IReadOnlyList<GoToEntry> files, string query)
    {
        if (query.Length == 0)
        {
            return [.. files.Take(Limit)];
        }

        var byPath = query.Contains('/', StringComparison.Ordinal);
        // The worst of the kept matches is on top, so a better one replaces it.
        var kept = new PriorityQueue<GoToEntry, (int Rank, int Length, string Path)>(Limit + 1,
            Comparer<(int Rank, int Length, string Path)>.Create(static (left, right) => Compare(right, left)));
        foreach (var file in files)
        {
            var rank = Rank(byPath ? file.Relative : file.Name, query);
            if (rank < 0)
            {
                continue;
            }

            var key = (rank, file.Relative.Length, file.Relative);
            if (kept.Count < Limit)
            {
                kept.Enqueue(file, key);
            }
            else
            {
                kept.EnqueueDequeue(file, key);
            }
        }

        var result = new GoToEntry[kept.Count];
        for (var index = result.Length - 1; index >= 0; index--)
        {
            result[index] = kept.Dequeue();
        }

        return result;
    }

    static int Compare((int Rank, int Length, string Path) left, (int Rank, int Length, string Path) right)
    {
        var order = left.Rank.CompareTo(right.Rank);
        order = order != 0 ? order : left.Length.CompareTo(right.Length);
        return order != 0 ? order : string.CompareOrdinal(left.Path, right.Path);
    }

    static int Rank(string text, string query)
    {
        var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (at == 0)
        {
            return text.Length == query.Length ? 0 : 1;
        }

        if (at > 0)
        {
            return 2;
        }

        // Most files fail here, so they are walked once.
        return !InOrder(text, query, wordStartsOnly: false) ? -1
            : InOrder(text, query, wordStartsOnly: true) ? 3 : 4;
    }

    static bool InOrder(string text, string query, bool wordStartsOnly)
    {
        var next = 0;
        for (var index = 0; index < text.Length && next < query.Length; index++)
        {
            if (char.ToUpperInvariant(text[index]) == char.ToUpperInvariant(query[next])
                && (!wordStartsOnly || StartsWord(text, index)))
            {
                next++;
            }
        }

        return next == query.Length;
    }

    static bool StartsWord(string text, int index) =>
        index == 0 || !char.IsLetterOrDigit(text[index - 1])
        || (char.IsUpper(text[index]) && char.IsLower(text[index - 1]))
        || (char.IsDigit(text[index]) && !char.IsDigit(text[index - 1]));
}

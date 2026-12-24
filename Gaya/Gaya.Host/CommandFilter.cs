namespace Gaya.Host;

/// <summary>The command palette's filter over command titles such as <c>File: Save All</c>.</summary>
static class CommandFilter
{
    /// <summary>
    /// The entries whose title holds every word of the query, ignoring case: titles that start with the query first,
    /// then those where every word starts a word, then the rest, each group by title.
    /// </summary>
    public static IEnumerable<T> Match<T>(IEnumerable<T> entries, string query, Func<T, string> title)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var whole = query.Trim();
        return entries
            .Where(entry => words.All(word => title(entry).Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(entry => Rank(title(entry), whole, words))
            .ThenBy(title, StringComparer.OrdinalIgnoreCase);
    }

    static int Rank(string title, string whole, string[] words) =>
        title.StartsWith(whole, StringComparison.OrdinalIgnoreCase) ? 0
        : words.All(word => StartsWord(title, word)) ? 1
        : 2;

    static bool StartsWord(string title, string word)
    {
        for (var at = title.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = title.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (at == 0 || !char.IsLetterOrDigit(title[at - 1]))
            {
                return true;
            }
        }

        return false;
    }
}

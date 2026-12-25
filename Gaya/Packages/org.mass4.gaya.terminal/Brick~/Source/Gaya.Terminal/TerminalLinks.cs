using System.Globalization;

namespace Gaya.Terminal;

/// <summary>A clickable range of columns of one row.</summary>
/// <param name="Start">The first column.</param>
/// <param name="End">The column after the last.</param>
/// <param name="Link">What it points at.</param>
/// <param name="Named">Whether the program named the target (OSC 8), so the text does not show it.</param>
sealed record TerminalRowLink(int Start, int End, ConsoleLink Link, bool Named);

/// <summary>Finds the links of a row: the ones the program named and the ones its text shows.</summary>
static class TerminalLinks
{
    public static IReadOnlyList<TerminalRowLink> Find(TerminalRow row, string? folder)
    {
        var links = Named(row);
        var columns = Columns(row);
        foreach (var link in ConsoleLinks.Find(row.Text, folder))
        {
            var (start, end) = (columns[link.Start], columns[link.Start + link.Length]);
            if (!links.Any(other => other.Start < end && start < other.End))
            {
                links.Add(new TerminalRowLink(start, end, link, false));
            }
        }

        return links;
    }

    // The links the program named, adjoining runs of one target taken together.
    static List<TerminalRowLink> Named(TerminalRow row)
    {
        List<TerminalRowLink> links = [];
        foreach (var run in row.Runs.Where(static run => run.Link is not null))
        {
            var target = Safe(run.Link!);
            if (target is null)
            {
                continue;
            }

            var end = run.Column + run.Columns;
            if (links.Count > 0 && links[^1].End == run.Column && links[^1].Link.Target == target)
            {
                links[^1] = links[^1] with { End = end };
            }
            else
            {
                links.Add(new TerminalRowLink(run.Column, end, new ConsoleLink(0, 0, target, 0, 0), true));
            }
        }

        return links;
    }

    /// <summary>
    /// The target of a link the program named, which is untrusted output: a web address, or an existing file or folder
    /// of this computer. Null for anything else.
    /// </summary>
    public static string? Safe(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            return null;
        }

        if (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
        {
            return parsed.AbsoluteUri;
        }

        return LocalFile(parsed);
    }

    // Another host would make Windows connect to a share.
    static bool IsHere(Uri file) => file.Host.Length == 0 || file.IsLoopback
        || file.Host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    static string? LocalFile(Uri parsed)
    {
        if (!parsed.IsFile || !IsHere(parsed))
        {
            return null;
        }

        var path = Uri.UnescapeDataString(parsed.AbsolutePath);
        if (OperatingSystem.IsWindows())
        {
            path = path.TrimStart('/').Replace('/', '\\');
        }

        // Either spelling of a share: asking whether it exists already connects to it.
        var share = path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal);
        return !share && Path.IsPathRooted(path) && Path.Exists(path)
            ? path
            : null;
    }

    /// <summary>The column of every character of the row's text, and of the position after it.</summary>
    static int[] Columns(TerminalRow row)
    {
        var columns = new int[row.Text.Length + 1];
        var index = 0;
        var column = 0;
        foreach (var run in row.Runs)
        {
            column = run.Column;
            var elements = StringInfo.GetTextElementEnumerator(run.Text);
            while (elements.MoveNext() && index < row.Text.Length)
            {
                var length = elements.GetTextElement().Length;
                for (var i = 0; i < length && index < row.Text.Length; i++)
                {
                    columns[index++] = column;
                }

                column += run.Columns > 1 && run.Text.Length == length ? run.Columns : 1;
            }
        }

        columns[row.Text.Length] = column;
        return columns;
    }
}

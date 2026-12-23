namespace Gaya.TextEditor.Lsp;

/// <summary>Turns a snippet into the plain text it inserts: tab stops vanish, placeholders keep their default text,
/// choices keep their first option, variables keep their default or vanish, and escaped characters stay as
/// typed.</summary>
public static class SnippetText
{
    /// <summary>The plain text of a snippet written in the protocol's snippet syntax.</summary>
    public static string Strip(string snippet)
    {
        var text = new StringBuilder(snippet.Length);
        var at = 0;
        Append(snippet, ref at, nested: false, text);
        return text.ToString();
    }

    static void Append(string snippet, ref int at, bool nested, StringBuilder text)
    {
        while (at < snippet.Length)
        {
            var c = snippet[at];
            if (nested && c == '}')
            {
                return;
            }
            if (c == '\\' && at + 1 < snippet.Length && snippet[at + 1] is '$' or '}' or '\\')
            {
                text.Append(snippet[at + 1]);
                at += 2;
                continue;
            }
            if (c == '$' && at + 1 < snippet.Length && AppendPlaceholder(snippet, ref at, text))
            {
                continue;
            }
            text.Append(c);
            at++;
        }
    }

    /// <summary>Reads a <c>$</c> form at <paramref name="at"/>; false leaves the position alone for a literal
    /// dollar.</summary>
    static bool AppendPlaceholder(string snippet, ref int at, StringBuilder text)
    {
        var next = snippet[at + 1];
        if (next == '{')
        {
            at += 2;
            AppendBraced(snippet, ref at, text);
            return true;
        }
        if (!char.IsAsciiDigit(next) && !IsNameStart(next))
        {
            return false;
        }
        at += 1;
        at += NameLength(snippet, at, char.IsAsciiDigit(next));
        return true;
    }

    static void AppendBraced(string snippet, ref int at, StringBuilder text)
    {
        var tabStop = at < snippet.Length && char.IsAsciiDigit(snippet[at]);
        at += NameLength(snippet, at, tabStop);
        if (at < snippet.Length && snippet[at] == ':')
        {
            at++;
            Append(snippet, ref at, nested: true, text);
        }
        else if (at < snippet.Length && snippet[at] == '|')
        {
            at++;
            AppendFirstChoice(snippet, ref at, text);
        }
        if (at < snippet.Length && snippet[at] == '}')
        {
            at++;
        }
    }

    static void AppendFirstChoice(string snippet, ref int at, StringBuilder text)
    {
        var end = snippet.IndexOf('|', at);
        var choices = end < 0 ? snippet[at..] : snippet[at..end];
        var comma = choices.IndexOf(',', StringComparison.Ordinal);
        text.Append(comma < 0 ? choices : choices[..comma]);
        at = end < 0 ? snippet.Length : end + 1;
    }

    static int NameLength(string snippet, int from, bool digits)
    {
        var length = 0;
        while (from + length < snippet.Length
            && (digits ? char.IsAsciiDigit(snippet[from + length]) : IsNameChar(snippet[from + length])))
        {
            length++;
        }
        return length;
    }

    static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_';

    static bool IsNameChar(char c) => IsNameStart(c) || char.IsAsciiDigit(c);
}

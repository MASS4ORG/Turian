using System.Text.RegularExpressions;

namespace Gaya.Ai;

/// <summary>
/// Styles Markdown in a message being written. The characters stay as typed, so positions in the text do not move.
/// </summary>
static partial class MessageFormat
{
    // shortcut: longer texts, usually pasted ones, stay plain, style only the visible lines if someone misses it.
    const int Longest = 20_000;

    /// <summary>The text with bold, italic, struck, code, headings, quotes and list marks styled.</summary>
    public static RichText Of(string text, ThemeTokens theme, Font? code)
    {
        var rich = new RichText(text);
        if (text.Length > Longest)
        {
            return rich;
        }

        foreach (var (kind, start, length) in Find(text))
        {
            rich.Style(start, length, kind switch
            {
                "code" => new() { Font = code, Color = theme.Info },
                "heading" => new() { Weight = 700 },
                "bold" => new() { Weight = 700 },
                "italic" => new() { Italic = true },
                "struck" => new() { Decoration = TextDecoration.Strikethrough },
                "quote" => new() { Italic = true, Color = theme.InkDim },
                _ => new() { Weight = 700, Color = theme.InkDim },
            });
        }

        return rich;
    }

    /// <summary>The marked ranges in order; they do not overlap.</summary>
    internal static IEnumerable<(string Kind, int Start, int Length)> Find(string text) =>
        Marks().Matches(text).Select(static match => match.Groups.Values.Skip(1).First(static g => g.Success))
            .Select(static kind => (kind.Name, kind.Index, kind.Length));

    [GeneratedRegex("""
        (?<code> ^```[^\n]*(?:\n(?!```)[^\n]*)*(?:\n```[^\n]*)? | `[^`\n]+` )
        | (?<heading> ^\#{1,6}[ ][^\n]+ )
        | (?<bold> \*\*(?=\S)[^*\n]+\*\* | (?<!\w)__(?=\S)[^_\n]+__(?!\w) )
        | (?<struck> ~~(?=\S)[^~\n]+~~ )
        | (?<italic> (?<![*\w])\*(?=[^\s*])[^*\n]+\*(?!\*) | (?<!\w)_(?=[^\s_])[^_\n]+_(?!\w) )
        | (?<quote> ^>[^\n]* )
        | (?<mark> ^[ \t]*(?:[-*+]|\d{1,9}[.)])(?=[ ]) )
        """, RegexOptions.Multiline | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Marks();
}

using System.Globalization;
using System.Text;

namespace Gaya.Sdk;

/// <summary>
/// Turns the raw lines of one stream into display text and styled spans. Colors carry over from line to line until the
/// program resets them, so use one parser per stream; not thread safe.
/// </summary>
public sealed class AnsiParser
{
    const char Escape = '\u001b';
    const int TabWidth = 8;

    readonly StringBuilder text = new();
    readonly List<ConsoleSpan> spans = [];
    ConsoleInk foreground;
    ConsoleInk background;
    ConsoleStyle style;

    /// <summary>Parses the next line of the stream.</summary>
    /// <param name="raw">The line without its line break.</param>
    /// <returns>The text a person would read, with tabs expanded, and its styled ranges.</returns>
    public (string Text, IReadOnlyList<ConsoleSpan> Spans) Parse(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        text.Clear();
        spans.Clear();
        var rewound = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var character = raw[i];
            if (character == Escape)
            {
                i = Sequence(raw, i);
            }
            else if (character == '\r')
            {
                rewound = true;
            }
            else if (character == '\t' || !char.IsControl(character))
            {
                if (rewound)
                {
                    text.Clear();
                    spans.Clear();
                    rewound = false;
                }

                Put(character);
            }
        }

        return (text.ToString(), spans.Count == 0 ? [] : [.. spans]);
    }

    void Put(char character)
    {
        if (character != '\t')
        {
            Append(character);
            return;
        }

        do
        {
            Append(' ');
        }
        while (text.Length % TabWidth != 0);
    }

    void Append(char character)
    {
        var position = text.Length;
        text.Append(character);
        if (foreground.IsDefault && background.IsDefault && style == ConsoleStyle.None)
        {
            return;
        }

        if (spans.Count > 0 && Continues(spans[^1], position))
        {
            spans[^1] = spans[^1] with { Length = spans[^1].Length + 1 };
        }
        else
        {
            spans.Add(new ConsoleSpan(position, 1, foreground, background, style));
        }
    }

    bool Continues(ConsoleSpan last, int position) => last.Start + last.Length == position
        && last == new ConsoleSpan(last.Start, last.Length, foreground, background, style);

    // Consumes the sequence that starts at the escape and returns the index of its last character.
    int Sequence(string raw, int start)
    {
        var i = start + 1;
        if (i >= raw.Length)
        {
            return start;
        }

        return raw[i] switch
        {
            '[' => Control(raw, i + 1),
            ']' => Command(raw, i),
            _ => Intermediates(raw, i),
        };
    }

    // A control sequence: parameters, then the character that names it. Only colors are read.
    int Control(string raw, int parameters)
    {
        var i = parameters;
        while (i < raw.Length && raw[i] is >= ' ' and <= '?')
        {
            i++;
        }

        if (i < raw.Length && raw[i] == 'm')
        {
            Graphics(raw[parameters..i]);
        }

        return Math.Min(i, raw.Length - 1);
    }

    // An operating system command ends with a bell or an escape and a backslash.
    static int Command(string raw, int i)
    {
        while (++i < raw.Length && raw[i] != '\a')
        {
            if (raw[i] == Escape && i + 1 < raw.Length && raw[i + 1] == '\\')
            {
                return i + 1;
            }
        }

        return Math.Min(i, raw.Length - 1);
    }

    static int Intermediates(string raw, int i)
    {
        while (i < raw.Length - 1 && raw[i] is >= ' ' and <= '/')
        {
            i++;
        }

        return i;
    }

    void Graphics(string parameters)
    {
        // Private sequences and ones with intermediate characters are not colors.
        if (parameters.AsSpan().ContainsAnyExcept("0123456789;:"))
        {
            return;
        }

        var parts = parameters.Split(';');
        for (var i = 0; i < parts.Length; i++)
        {
            var sub = parts[i].Split(':');
            var code = Number(sub[0]);
            if (code is 38 or 48)
            {
                i += Color(code, sub, parts.AsSpan(i + 1));
            }
            else if (code == 4 && sub.Length > 1 && Number(sub[1]) == 0)
            {
                style &= ~ConsoleStyle.Underline;
            }
            else
            {
                Apply(code);
            }
        }
    }

    // Sets an extended color and returns how many of the following parameters it used.
    int Color(int code, string[] sub, ReadOnlySpan<string> following)
    {
        var colon = sub.Length > 1;
        var ink = Extended(colon ? sub.AsSpan(1) : following, colon, out var used);
        if (ink is { } color)
        {
            (code == 38 ? ref foreground : ref background) = color;
        }

        return colon ? 0 : used;
    }

    // The arguments after 38 or 48: "5;n" or "2;r;g;b"; the colon form of the latter may hold a color space id first.
    static ConsoleInk? Extended(ReadOnlySpan<string> arguments, bool colonForm, out int used)
    {
        used = 0;
        if (arguments.Length == 0)
        {
            return null;
        }

        var mode = Number(arguments[0]);
        var count = Count(mode);
        used = Math.Min(arguments.Length, count + 1);
        var first = colonForm && mode == 2 && arguments.Length > 4 ? 2 : 1;
        if (count == 0 || arguments.Length < first + count)
        {
            return null;
        }

        return mode == 5
            ? ConsoleInk.Palette(Channel(arguments[first]))
            : ConsoleInk.Rgb(Channel(arguments[first]), Channel(arguments[first + 1]), Channel(arguments[first + 2]));
    }

    // How many numbers follow the mode: a palette index, or red, green and blue.
    static int Count(int mode) => mode switch
    {
        5 => 1,
        2 => 3,
        _ => 0,
    };

    static byte Channel(string value) => (byte)Math.Clamp(Number(value), 0, 255);

    static int Number(string value) => value.Length == 0 ? 0
        : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1;

    void Apply(int code)
    {
        switch (code)
        {
            case 0:
                (foreground, background, style) = (default, default, ConsoleStyle.None);
                break;
            case 1: style |= ConsoleStyle.Bold; break;
            case 2: style |= ConsoleStyle.Faint; break;
            case 3: style |= ConsoleStyle.Italic; break;
            case 4: style |= ConsoleStyle.Underline; break;
            case 7: style |= ConsoleStyle.Inverse; break;
            case 9: style |= ConsoleStyle.Strikethrough; break;
            case 22: style &= ~(ConsoleStyle.Bold | ConsoleStyle.Faint); break;
            case 23: style &= ~ConsoleStyle.Italic; break;
            case 24: style &= ~ConsoleStyle.Underline; break;
            case 27: style &= ~ConsoleStyle.Inverse; break;
            case 29: style &= ~ConsoleStyle.Strikethrough; break;
            case >= 30 and <= 37: foreground = ConsoleInk.Palette((byte)(code - 30)); break;
            case 39: foreground = default; break;
            case >= 40 and <= 47: background = ConsoleInk.Palette((byte)(code - 40)); break;
            case 49: background = default; break;
            case >= 90 and <= 97: foreground = ConsoleInk.Palette((byte)(code - 90 + 8)); break;
            case >= 100 and <= 107: background = ConsoleInk.Palette((byte)(code - 100 + 8)); break;
        }
    }
}

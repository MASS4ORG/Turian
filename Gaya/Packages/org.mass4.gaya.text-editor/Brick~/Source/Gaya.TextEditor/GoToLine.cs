using System.Globalization;

namespace Gaya.TextEditor;

/// <summary>Reads what the user types into the go-to-line box.</summary>
static class GoToLine
{
    /// <summary>Parses <c>line</c> or <c>line:column</c>, both 1-based.</summary>
    /// <param name="text">What was typed.</param>
    /// <param name="line">The line, or zero when the text is not a position.</param>
    /// <param name="column">The column, one when none was given.</param>
    /// <returns>Whether the text is a position.</returns>
    public static bool TryParse(string? text, out int line, out int column)
    {
        line = 0;
        column = 1;
        var parts = (text ?? string.Empty).Split(':', 2, StringSplitOptions.TrimEntries);
        if (!TryNumber(parts[0], out var parsedLine))
        {
            return false;
        }

        var parsedColumn = 1;
        if (parts.Length == 2 && parts[1].Length > 0 && !TryNumber(parts[1], out parsedColumn))
        {
            return false;
        }

        line = parsedLine;
        column = parsedColumn;
        return true;
    }

    static bool TryNumber(string text, out int number) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
}

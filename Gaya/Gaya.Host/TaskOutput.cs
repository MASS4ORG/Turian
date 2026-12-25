using System.Text.RegularExpressions;

namespace Gaya.Host;

/// <summary>One line of a task's output and where it came from.</summary>
/// <param name="Line">The text, colors and links.</param>
/// <param name="IsError">Whether the line came from the process's error stream.</param>
/// <param name="Severity">Set when an uncolored line reads as a compiler or log error or warning.</param>
public sealed partial record TaskOutputLine(ConsoleLine Line, bool IsError, StatusKind? Severity)
{
    /// <summary>The text.</summary>
    public string Text => Line.Text;

    /// <summary>Makes a line, reading its severity from the text when the program gave it no color.</summary>
    /// <param name="line">The line.</param>
    /// <param name="isError">Whether it came from the error stream.</param>
    /// <returns>The output line.</returns>
    public static TaskOutputLine From(ConsoleLine line, bool isError)
    {
        ArgumentNullException.ThrowIfNull(line);

        StatusKind? severity = null;
        if (line.Spans.All(static span => span.Foreground.IsDefault))
        {
            severity = ErrorPattern().IsMatch(line.Text) ? StatusKind.Error
                : WarningPattern().IsMatch(line.Text) ? StatusKind.Warning
                : null;
        }

        return new TaskOutputLine(line, isError, severity);
    }

    [GeneratedRegex(@"(?:^|[\s\]])(?:error|fail|crit):|: (?:fatal )?error \w+:", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorPattern();

    [GeneratedRegex(@"(?:^|[\s\]])(?:warn|warning):|: warning \w+:", RegexOptions.IgnoreCase)]
    private static partial Regex WarningPattern();
}

using System.Collections;
using System.Text;

namespace Gaya.Terminal;

/// <summary>Starts a program behind the operating system's pseudoterminal.</summary>
static class PseudoTerminal
{
    // What the terminal the studio was started from says about itself.
    static readonly string[] Inherited =
        ["TERM_PROGRAM_VERSION", "VTE_VERSION", "WT_SESSION", "TERMCAP", "COLUMNS", "LINES"];

    public static IPseudoTerminal Start(ProcessLaunch launch, int columns, int rows)
    {
        if (launch.WorkingDirectory is { Length: > 0 } folder && !Directory.Exists(folder))
        {
            throw new InvalidOperationException($"Could not start '{launch.FileName}': {folder} does not exist.");
        }

        var environment = BuildEnvironment(launch);
        columns = Math.Clamp(columns, 2, short.MaxValue);
        rows = Math.Clamp(rows, 1, short.MaxValue);
        return OperatingSystem.IsWindows()
            ? WindowsPseudoTerminal.Start(launch, environment, columns, rows)
            : UnixPseudoTerminal.Start(launch, environment, columns, rows);
    }

    /// <summary>The studio's environment made to describe this terminal, then the launch's own values.</summary>
    static SortedDictionary<string, string> BuildEnvironment(ProcessLaunch launch)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var environment = new SortedDictionary<string, string>(comparer);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var name = (string)entry.Key;
            if (DescribesAnotherTerminal(name))
            {
                continue;
            }

            environment[name] = (string?)entry.Value ?? "";
        }

        environment["TERM"] = "xterm-256color";
        environment["COLORTERM"] = "truecolor";
        environment["TERM_PROGRAM"] = "Gaya";
        foreach (var (name, value) in launch.Environment ?? new Dictionary<string, string>())
        {
            environment[name] = value;
        }

        return environment;
    }

    static bool DescribesAnotherTerminal(string name) => Inherited.Contains(name)
        || name.StartsWith("KITTY_", StringComparison.Ordinal)
        || name.StartsWith("GHOSTTY_", StringComparison.Ordinal);

    /// <summary>Quotes the arguments as the C runtime splits them again.</summary>
    internal static string CommandLine(ProcessLaunch launch)
    {
        var line = new StringBuilder();
        foreach (var argument in (string[])[launch.FileName, .. launch.Arguments])
        {
            if (line.Length > 0)
            {
                line.Append(' ');
            }

            if (argument.Length > 0 && argument.AsSpan().IndexOfAny(" \t\n\v\"") < 0)
            {
                line.Append(argument);
                continue;
            }

            line.Append('"');
            var backslashes = 0;
            foreach (var character in argument)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }

                // Backslashes only escape before a quote, where each must itself be escaped.
                line.Append('\\', character == '"' ? (backslashes * 2) + 1 : backslashes).Append(character);
                backslashes = 0;
            }

            line.Append('\\', backslashes * 2).Append('"');
        }

        return line.ToString();
    }
}

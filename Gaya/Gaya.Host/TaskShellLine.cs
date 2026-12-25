using System.Text;

namespace Gaya.Host;

/// <summary>
/// Builds the process that runs a task's command line in a shell. The command is the user's own shell text; every
/// argument is quoted for the shell so that spaces, quotes and shell operators in it stay data and never become syntax.
/// The shell is Windows PowerShell on Windows and <c>sh</c> elsewhere.
/// </summary>
public static class TaskShellLine
{
    // PowerShell ends a single-quoted string at any of these typographic quotes, so each is doubled like the ASCII one.
    const string PowerShellQuotes = "'‘’‚‛";

    /// <summary>The shell process for the current platform.</summary>
    /// <param name="command">The command text, passed to the shell as written.</param>
    /// <param name="arguments">The arguments, each quoted.</param>
    /// <param name="workingDirectory">The folder to start in.</param>
    /// <param name="environment">Variables added to the environment, or null.</param>
    /// <returns>The launch.</returns>
    public static ProcessLaunch Create(string command, IReadOnlyList<string> arguments, string? workingDirectory,
        IReadOnlyDictionary<string, string>? environment) =>
        Create(command, arguments, workingDirectory, environment, OperatingSystem.IsWindows());

    /// <summary>The shell process for a platform.</summary>
    /// <param name="command">The command text, passed to the shell as written.</param>
    /// <param name="arguments">The arguments, each quoted.</param>
    /// <param name="workingDirectory">The folder to start in.</param>
    /// <param name="environment">Variables added to the environment, or null.</param>
    /// <param name="windows">True for Windows PowerShell, false for <c>sh</c>.</param>
    /// <returns>The launch.</returns>
    public static ProcessLaunch Create(string command, IReadOnlyList<string> arguments, string? workingDirectory,
        IReadOnlyDictionary<string, string>? environment, bool windows)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(arguments);

        var line = Line(command, arguments, windows);
        return windows
            ? new ProcessLaunch("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
                    "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); " + line],
                workingDirectory, environment)
            : new ProcessLaunch("sh", ["-c", line], workingDirectory, environment);
    }

    /// <summary>The command line a shell receives.</summary>
    /// <param name="command">The command text, passed as written.</param>
    /// <param name="arguments">The arguments, each quoted.</param>
    /// <param name="windows">True for PowerShell quoting, false for <c>sh</c> quoting.</param>
    /// <returns>The line.</returns>
    public static string Line(string command, IReadOnlyList<string> arguments, bool windows)
    {
        var line = new StringBuilder();
        var trimmed = command.Trim();
        if (windows && trimmed.Length > 0 && trimmed[0] is '"' or '\'')
        {
            // A quoted first word is a string to PowerShell unless it is called.
            line.Append("& ");
        }

        line.Append(trimmed);
        foreach (var argument in arguments)
        {
            line.Append(' ').Append(windows ? QuotePowerShell(argument) : QuoteSh(argument));
        }

        return line.ToString();
    }

    /// <summary>Quotes an argument for <c>sh</c>.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>The argument, in single quotes unless it holds only characters that are plain.</returns>
    public static string QuoteSh(string argument) => IsPlain(argument, "_-./:+=@%,")
        ? argument
        : "'" + argument.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>Quotes an argument for PowerShell.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>The argument, in single quotes unless it holds only characters that are plain.</returns>
    public static string QuotePowerShell(string argument)
    {
        if (IsPlain(argument, "_-./\\:+="))
        {
            return argument;
        }

        var quoted = new StringBuilder("'");
        foreach (var character in argument)
        {
            quoted.Append(character);
            if (PowerShellQuotes.Contains(character, StringComparison.Ordinal))
            {
                quoted.Append(character);
            }
        }

        return quoted.Append('\'').ToString();
    }

    static bool IsPlain(string argument, string extra) =>
        argument.Length > 0 && argument.All(character => char.IsAsciiLetterOrDigit(character) || extra.Contains(character));
}

namespace Gaya.Ai;

/// <summary>Finds agent programs, also where a studio started from the desktop has no PATH entry for them.</summary>
static class ProgramLocator
{
    static readonly char[] ShellCharacters = ['&', '|', '<', '>', '^', '%', '!', '"', '\r', '\n'];

    public static string? Find(string name, string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return File.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;
        }

        if (name.Contains('/') || name.Contains('\\'))
        {
            return File.Exists(name) ? Path.GetFullPath(name) : null;
        }

        return FindIn(name, Folders(), Extensions());
    }

    /// <summary>A path the user typed, with <c>~</c> as their home folder.</summary>
    public static string Expand(string path)
    {
        path = path.Trim();
        return path is "~" || path.StartsWith("~/", StringComparison.Ordinal)
               || path.StartsWith("~\\", StringComparison.Ordinal)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..]
            : path;
    }

    internal static string? FindIn(string name, IEnumerable<string> folders, IReadOnlyList<string> extensions) =>
        folders.SelectMany(folder => extensions.Select(extension => Path.Combine(folder, name + extension)))
            .FirstOrDefault(File.Exists);

    static IReadOnlyList<string> Extensions() => !OperatingSystem.IsWindows()
        ? [string.Empty]
        : [.. (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries), ".ps1", string.Empty];

    static IEnumerable<string> Folders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] extra =
        [
            Path.Combine(home, ".local", "bin"), Path.Combine(home, ".opencode", "bin"),
            Path.Combine(home, ".bun", "bin"), Path.Combine(home, ".npm-global", "bin"),
            "/usr/local/bin", "/opt/homebrew/bin",
        ];
        var path = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return path.Concat(extra).Distinct();
    }

    /// <summary>How to run a program file, wrapping the Windows script shims in their interpreter.</summary>
    public static ProcessStartInfo StartInfo(string file, IReadOnlyList<string> arguments)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();
        if (OperatingSystem.IsWindows() && extension is ".cmd" or ".bat")
        {
            return CommandScript(file, arguments);
        }

        var start = OperatingSystem.IsWindows() && extension == ".ps1"
            ? PowerShellScript(file)
            : new ProcessStartInfo(file);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    // cmd.exe parses the line again, so anything it would interpret is refused instead of escaped.
    internal static ProcessStartInfo CommandScript(string file, IReadOnlyList<string> arguments)
    {
        if (arguments.Append(file).Any(static argument => argument.IndexOfAny(ShellCharacters) >= 0))
        {
            throw new AgentException($"{file} cannot be run with characters that cmd.exe would interpret.");
        }

        var line = string.Join(' ', arguments.Prepend(file).Select(static argument => $"\"{argument}\""));
        return new ProcessStartInfo("cmd.exe") { Arguments = $"/d /s /c \"{line}\"" };
    }

    internal static ProcessStartInfo PowerShellScript(string file)
    {
        var start = new ProcessStartInfo("powershell.exe");
        foreach (var argument in (string[])["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", file])
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    /// <summary>Splits a command line the user typed into the program and its arguments; quotes group words.</summary>
    public static IReadOnlyList<string> Split(string commandLine)
    {
        var parts = new List<string>();
        var word = new StringBuilder();
        var quote = '\0';
        var started = false;
        foreach (var c in commandLine)
        {
            if (quote != '\0' ? c == quote : c is '"' or '\'')
            {
                quote = quote == '\0' ? c : '\0';
                started = true;
            }
            else if (quote == '\0' && char.IsWhiteSpace(c))
            {
                End();
            }
            else
            {
                word.Append(c);
                started = true;
            }
        }

        End();
        return parts;

        void End()
        {
            if (started)
            {
                parts.Add(word.ToString());
            }

            word.Clear();
            started = false;
        }
    }
}

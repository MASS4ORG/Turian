namespace Gaya.Terminal;

/// <summary>A shell the user can open a terminal with.</summary>
sealed record TerminalShell(string Id, string Name, ProcessLaunch Launch);

/// <summary>Finds the user's shells, the preferred one first.</summary>
static class TerminalShells
{
    static readonly string[] NotShells = ["rbash", "nologin", "false", "git-shell", "tmux", "screen"];

    public static IReadOnlyList<TerminalShell> Find() =>
        OperatingSystem.IsWindows() ? FindWindows() : FindUnix();

    static List<TerminalShell> FindUnix()
    {
        var listed = File.Exists("/etc/shells") ? File.ReadAllLines("/etc/shells") : [];
        return FromPaths([Environment.GetEnvironmentVariable("SHELL") ?? "", .. listed]);
    }

    /// <summary>The existing shells among <paramref name="paths"/>, once per name and per real file.</summary>
    internal static List<TerminalShell> FromPaths(IEnumerable<string> paths)
    {
        // macOS terminals start login shells; elsewhere the desktop session already ran the profile.
        string[] arguments = OperatingSystem.IsMacOS() ? ["-l"] : [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var shells = new List<TerminalShell>();
        var existing = paths.Select(static line => line.Trim())
            .Where(static line => line.StartsWith('/') && File.Exists(line));
        foreach (var path in existing)
        {
            var name = Path.GetFileName(path);
            var real = File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
            if (IsNew(seen, name, real))
            {
                shells.Add(new TerminalShell(name, name, new ProcessLaunch(path, arguments, null, null)));
            }
        }

        return shells;
    }

    static bool IsNew(HashSet<string> seen, string name, string real)
    {
        if (NotShells.Contains(name) || seen.Contains(name) || seen.Contains(real))
        {
            return false;
        }

        seen.Add(name);
        seen.Add(real);
        return true;
    }

    static List<TerminalShell> FindWindows()
    {
        var shells = new List<TerminalShell>();
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var search = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);

        Add("pwsh", "PowerShell",
            search.Where(folder => folder.Length > 0).Select(folder => Path.Combine(folder, "pwsh.exe"))
                .Append(Path.Combine(programs, "PowerShell", "7", "pwsh.exe")));
        Add("powershell", "Windows PowerShell",
            [Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe")]);
        Add("cmd", "Command Prompt",
            [Environment.GetEnvironmentVariable("ComSpec") ?? "", Path.Combine(system, "cmd.exe")]);
        Add("git-bash", "Git Bash", [Path.Combine(programs, "Git", "bin", "bash.exe")], "--login", "-i");
        return shells;

        void Add(string id, string name, IEnumerable<string> candidates, params string[] arguments)
        {
            if (candidates.FirstOrDefault(File.Exists) is { } path)
            {
                shells.Add(new TerminalShell(id, name, new ProcessLaunch(path, arguments, null, null)));
            }
        }
    }
}

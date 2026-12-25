namespace Gaya.Host;

/// <summary>Starts another window of this application.</summary>
public static class HostProcess
{
    static readonly HashSet<string> ArgumentsWithValues = [LaunchArguments.ProjectOption, "--scene", "--dump", "--script"];

    /// <summary>Starts this executable again on a target, keeping its host options but dropping its own target.</summary>
    /// <param name="target">The folder or file the new window opens, passed as its first argument.</param>
    public static void LaunchWindow(string target)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            return;
        }

        var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in BuildArguments(executable, Environment.GetCommandLineArgs(), target))
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process.Start(startInfo)?.Dispose();
    }

    /// <summary>The arguments a new window gets: the program when run under <c>dotnet</c>, the target, then the kept options.</summary>
    /// <param name="processPath">The executable that runs this process.</param>
    /// <param name="commandLine">The command line as <see cref="Environment.GetCommandLineArgs"/> reports it.</param>
    /// <param name="target">The folder or file the new window opens.</param>
    /// <returns>The argument list, in order.</returns>
    public static IReadOnlyList<string> BuildArguments(string processPath, IReadOnlyList<string> commandLine, string target)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var arguments = new List<string>();

        // Under `dotnet X.dll` the host is dotnet, and the program is the first command-line argument.
        if (commandLine.Count > 0
            && Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            arguments.Add(commandLine[0]);
        }

        arguments.Add(target);
        var first = commandLine.Count > 1 && !commandLine[1].StartsWith('-') ? 2 : 1;
        for (var index = first; index < commandLine.Count; index++)
        {
            if (ArgumentsWithValues.Contains(commandLine[index]))
            {
                index++;
                continue;
            }

            arguments.Add(commandLine[index]);
        }

        return arguments;
    }
}

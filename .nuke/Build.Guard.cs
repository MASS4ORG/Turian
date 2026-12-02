namespace Build;

/// <summary>
/// Keeps the build from overwriting binaries of a Studio that runs from this checkout.
/// </summary>
sealed partial class Build
{
    const string AllowRunningStudioVariable = "TURIAN_ALLOW_RUNNING_STUDIO";
    const string StudioModuleName = "Turian.Editor.Studio";

    /// <summary>
    /// Fails the build while a Studio launched from this checkout runs, because the build rewrites its binaries.
    /// Setting TURIAN_ALLOW_RUNNING_STUDIO=1 turns the failure into a warning.
    /// </summary>
    void GuardRunningStudio()
    {
        var studios = FindRunningStudios();
        if (studios.Count == 0)
        {
            return;
        }

        var running = string.Join("; ", studios.Select(static studio => $"PID {studio.Id} at {studio.Path}"));
        if (Environment.GetEnvironmentVariable(AllowRunningStudioVariable) == "1")
        {
            Log.Warning("Building while a Studio from this checkout runs: {Running}", running);
            return;
        }

        throw new InvalidOperationException(
            $"A Studio from this checkout is running: {running}. " +
            $"Close it, or set {AllowRunningStudioVariable}=1 to build anyway.");
    }

    List<(int Id, string Path)> FindRunningStudios()
    {
        var studios = new List<(int Id, string Path)>();
        var root = RootDirectory.ToString() + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                var path = ModulePath(process);
                if (path is not null
                    && IsStudioFileName(Path.GetFileName(path), comparison)
                    && path.StartsWith(root, comparison))
                {
                    studios.Add((process.Id, path));
                }
            }
        }

        return studios;
    }

    static bool IsStudioFileName(string fileName, StringComparison comparison) =>
        fileName.Equals(StudioModuleName, comparison) || fileName.Equals($"{StudioModuleName}.exe", comparison);

    static string ModulePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Win32Exception)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}

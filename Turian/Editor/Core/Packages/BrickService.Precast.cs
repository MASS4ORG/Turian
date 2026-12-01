using MASS4.Bricks;

namespace Turian.Editor.Core;

public static partial class BrickService
{
    /// <summary>The C# projects under a brick's source folders, which own their precast output through their own build target.</summary>
    static List<string> PrecastProjects(string packageRoot, PackageManifest manifest) =>
    [
        .. SourcePaths(manifest).Select(path => Path.Combine(packageRoot, path)).Where(Directory.Exists)
            .SelectMany(static folder => Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            .Where(static project => !project.Split(Path.DirectorySeparatorChar).Any(static part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>
    /// Builds the brick's own projects in Release; their precast target writes the assemblies into the payload folders.
    /// A failed build leaves no payload, so stale assemblies cannot outlive broken sources; any other failure restores
    /// the previous payload.
    /// </summary>
    static async Task<PackagePrecast> PrecastProjectsAsync(string packageRoot, IReadOnlyList<string> projects,
        ILogger logger)
    {
        using var backup = PrecastBackup.Create(BrickAssemblies.PrecastDirectories(packageRoot));
        DeletePrecastDirectories(packageRoot);
        var restore = true;
        try
        {
            foreach (var project in projects)
            {
                logger.LogInformation("Building {Project}", Path.GetRelativePath(packageRoot, project));
                try
                {
                    await BuildProjectAsync(project).ConfigureAwait(false);
                }
                catch (PackageException)
                {
                    restore = false;
                    DeletePrecastDirectories(packageRoot);
                    throw;
                }
            }

            var payload = BrickAssemblies.PrecastDirectory(packageRoot);
            var result = new PackagePrecast { BuiltWith = { [ProjectPackages.HostName] = ProjectPackages.EngineVersion } };
            foreach (var name in projects.Select(static p => Path.GetFileNameWithoutExtension(p)))
            {
                if (File.Exists(Path.Combine(payload, "editor", $"{name}.dll")))
                {
                    result.EditorAssemblies.Add(name);
                }
                else if (File.Exists(Path.Combine(payload, "lib", $"{name}.dll")))
                {
                    result.Assemblies.Add(name);
                }
                else
                {
                    throw new PackageException($"Building {name} did not write {name}.dll into {payload}; its project needs a precast target.");
                }
            }

            _ = SyncPrecastDependencies(packageRoot, logger);
            return result;
        }
        catch when (restore)
        {
            backup.Restore();
            throw;
        }
    }

    /// <summary>Removes the payload folders so a build reads the brick's sources, never its previous assemblies.</summary>
    static void DeletePrecastDirectories(string packageRoot)
    {
        foreach (var directory in BrickAssemblies.PrecastDirectories(packageRoot).Where(Directory.Exists))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    static async Task BuildProjectAsync(string project)
    {
        var start = new ProcessStartInfo(DotnetLocator.Find())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "build", project, "-c", "Release", "-nologo", "-v:q" })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new PackageException("Could not start dotnet build for the brick project.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new PackageException($"Building {Path.GetFileName(project)} timed out after 10 minutes.");
        }

        if (process.ExitCode != 0)
        {
            throw new PackageException($"Building {Path.GetFileName(project)} failed:{Environment.NewLine}{await output}{await error}");
        }
    }

    /// <summary>A copy of the existing payload folders, kept until the new payload is produced so a failure cannot destroy it.</summary>
    sealed class PrecastBackup : IDisposable
    {
        readonly string scratch = Path.Combine(Path.GetTempPath(), $"turian-precast-backup-{Guid.NewGuid():N}");
        readonly IReadOnlyList<string> directories;

        PrecastBackup(IReadOnlyList<string> directories) => this.directories = directories;

        public static PrecastBackup Create(IReadOnlyList<string> directories)
        {
            var backup = new PrecastBackup(directories);
            for (var i = 0; i < directories.Count; i++)
            {
                if (Directory.Exists(directories[i]))
                {
                    CopyTree(directories[i], Path.Combine(backup.scratch, i.ToString()));
                }
            }

            return backup;
        }

        public void Restore()
        {
            for (var i = 0; i < directories.Count; i++)
            {
                if (Directory.Exists(directories[i]))
                {
                    Directory.Delete(directories[i], recursive: true);
                }

                var saved = Path.Combine(scratch, i.ToString());
                if (Directory.Exists(saved))
                {
                    CopyTree(saved, directories[i]);
                }
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(scratch))
            {
                Directory.Delete(scratch, recursive: true);
            }
        }

        static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }
    }
}

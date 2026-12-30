namespace Turian.Editor.Core;

/// <summary>
/// Common setup and helpers shared by all compiler/exporter implementations.
/// </summary>
public abstract class CompilerBase(IAppSettings settings, ILogger logger)
{
    const string restoreStampFileName = "restore.stamp";

    /// <summary>App settings resolved at construction time.</summary>
    protected readonly BuildAppSettings Settings = new BuildAppSettings().Load(settings) as BuildAppSettings
        ?? throw new InvalidOperationException("Settings could not be loaded.");

    /// <summary>Logger instance.</summary>
    protected readonly ILogger Logger = logger;

    /// <summary>Settings replacing the project's of the same kind in this build, such as a build profile's.</summary>
    protected virtual ProjectSettingsCollection? SettingsOverrides => null;

    // ── Setup ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Validates settings, ensures MSBuildLocator is registered, generates the .csproj,
    /// and restores NuGet packages only when the generated project inputs changed.
    /// </summary>
    protected async Task<string> SetupAsync(Func<string> generateCsProjFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(generateCsProjFile);

        var csprojFilePaths = await SetupAsync(() => [generateCsProjFile()], cancellationToken).ConfigureAwait(false);
        return csprojFilePaths[^1];
    }

    /// <summary>
    /// Like <see cref="SetupAsync(Func{string}, CancellationToken)"/> for several generated projects, each restored when its own
    /// inputs changed.
    /// </summary>
    protected async Task<IReadOnlyList<string>> SetupAsync(Func<IReadOnlyList<string>> generateCsProjFiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(generateCsProjFiles);

        if (SettingsOverrides is { } overrides)
        {
            ProjectSettingsLoader.LoadFromSources(Settings, overrides);
        }

        UserCodeValidation.Report(Settings.AssetsAbsoluteDir, Logger);
        ValidateStartupSceneSettings();
        ProjectSettingsLoader.WriteIndex(Settings.AssetsAbsoluteDir,
            Path.Combine(Settings.CacheAbsoluteDir, ProjectSettingsLoader.IndexFileName), SettingsOverrides);
        ProjectIcon.Write(Settings, Settings.CacheAbsoluteDir);

        if (!MSBuildLocator.IsRegistered)
        {
            MSBuildLocator.RegisterDefaults();
        }

        var csprojFilePaths = generateCsProjFiles();
        if (csprojFilePaths.Count == 0 || csprojFilePaths.Any(string.IsNullOrEmpty))
        {
            Logger.LogError("csproj generation returned an empty path");
            throw new InvalidOperationException("Compilation failed.");
        }

        foreach (var csprojFilePath in csprojFilePaths)
        {
            try
            {
                if (ShouldRestorePackages(csprojFilePath))
                {
                    await RestorePackages(csprojFilePath, cancellationToken).ConfigureAwait(false);
                    UpdateRestoreStamp(csprojFilePath);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Logger.LogError(e, "Package restore failed");
                throw;
            }
        }

        return csprojFilePaths;
    }

    // ── Output path helpers ────────────────────────────────────────────────────

    /// <summary>
    /// Returns a fixed DLL output path inside <paramref name="slotDirectory"/> so the
    /// A/B swap strategy writes to a deterministic location.
    /// </summary>
    protected string SlotAssemblyOutputPath(string slotDirectory) =>
        Path.Combine(slotDirectory, $"{Settings.TitleToPathFriendly}.dll");

    /// <summary>Returns the "publish" output directory for an export build.</summary>
    protected static string ExportOutputDir(string absolutePath, string pathInter) =>
        Path.Combine(absolutePath, pathInter);

    // ── Utilities ──────────────────────────────────────────────────────────────

    /// <summary>Ensures the directory of <paramref name="path"/> exists.</summary>
    protected static void EnsureDirectory(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    /// <summary>Restores NuGet packages for the given project.</summary>
    public async Task RestorePackages(string csprojFilePath, CancellationToken cancellationToken = default)
    {
        Logger.LogDebug("Restoring packages: {Path}", csprojFilePath);

        var startInfo = new ProcessStartInfo(DotnetLocator.Find())
        {
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(csprojFilePath)),
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("restore");
        startInfo.ArgumentList.Add(Path.GetFullPath(csprojFilePath));
        WithoutLocatorEnvironment(startInfo);

        var (exitCode, stdout, stderr) = await RunAsync(startInfo, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            Logger.LogError("Package restore failed.\nSTDOUT:\n{Out}\nSTDERR:\n{Err}", stdout, stderr);
            throw new InvalidOperationException("Package restore failed.");
        }
    }

    /// <summary>
    /// Runs a process and returns what it wrote. Cancelling stops it and every process it started before returning.
    /// </summary>
    /// <param name="startInfo">The process, with both outputs redirected.</param>
    /// <param name="cancellationToken">Stops the process.</param>
    /// <returns>The exit code and both outputs.</returns>
    internal static async Task<(int ExitCode, string Output, string Error)> RunAsync(ProcessStartInfo startInfo,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process();
        process.StartInfo = startInfo;
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return (process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }

    /// <summary>
    /// Removes the MSBuild paths <see cref="MSBuildLocator"/> put in this process's environment, so a child
    /// <c>dotnet</c> uses the SDK it resolves itself. Inherited, they pair one SDK's MSBuild with another SDK's host
    /// whenever several SDKs are installed, and the child fails without an error.
    /// </summary>
    /// <param name="startInfo">The child process to start.</param>
    /// <returns>The same <paramref name="startInfo"/>.</returns>
    public static ProcessStartInfo WithoutLocatorEnvironment(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        foreach (var variable in LocatorVariables)
        {
            startInfo.Environment.Remove(variable);
        }

        return startInfo;
    }

    static readonly string[] LocatorVariables = ["MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildSDKsPath"];

    // ── Restore caching ────────────────────────────────────────────────────────

    bool ShouldRestorePackages(string csprojFilePath)
    {
        // The stamp only records that a restore ran; a build passes --no-restore, so a missing or
        // deleted assets file must force a restore regardless of the stamp.
        if (!File.Exists(GetAssetsPath(csprojFilePath)))
        {
            return true;
        }

        var restoreStampPath = GetRestoreStampPath(csprojFilePath);
        if (!File.Exists(restoreStampPath))
        {
            return true;
        }

        var stampLastWriteUtc = File.GetLastWriteTimeUtc(restoreStampPath);
        return IsRestoreInputNewerThanStamp(csprojFilePath, stampLastWriteUtc);
    }

    void UpdateRestoreStamp(string csprojFilePath)
    {
        var restoreStampPath = GetRestoreStampPath(csprojFilePath);
        EnsureDirectory(restoreStampPath);
        File.WriteAllText(
            restoreStampPath,
            $"RestoredAtUtc={DateTimeOffset.UtcNow:O}{Environment.NewLine}Project={csprojFilePath}");
    }

    bool IsRestoreInputNewerThanStamp(string csprojFilePath, DateTime stampLastWriteUtc)
    {
        if (File.GetLastWriteTimeUtc(csprojFilePath) > stampLastWriteUtc)
        {
            return true;
        }

        var directory = Path.GetDirectoryName(csprojFilePath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return true;
        }

        foreach (var filePath in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            if (string.Equals(filePath, GetRestoreStampPath(csprojFilePath), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (File.GetLastWriteTimeUtc(filePath) > stampLastWriteUtc)
            {
                return true;
            }
        }

        return false;
    }

    static string GetRestoreStampPath(string csprojFilePath)
    {
        var directory = Path.GetDirectoryName(csprojFilePath)
            ?? throw new InvalidOperationException("Could not determine generated project directory.");

        return Path.Combine(directory, restoreStampFileName);
    }

    static string GetAssetsPath(string csprojFilePath)
    {
        var directory = Path.GetDirectoryName(csprojFilePath)
            ?? throw new InvalidOperationException("Could not determine generated project directory.");

        return Path.Combine(directory, "obj", "project.assets.json");
    }

    // ── Validation ─────────────────────────────────────────────────────────────

    void ValidateStartupSceneSettings()
    {
        if (Settings.Get<PlayerSettings>().StartupScene is not { IsEmpty: false })
        {
            const string message = "Build failed: the project's Player Settings must define a valid StartupScene.";
            Logger.LogError(message);
            throw new InvalidOperationException(message);
        }
    }
}

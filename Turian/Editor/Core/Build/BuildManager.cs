namespace Turian.Editor.Core;

/// <summary>
/// Central coordinator for all build operations: compilation, play, export, hot-reload.
///
/// <para>
/// Consumers (UI or CLI) interact via the public async methods and subscribe to the
/// events exposed by <see cref="TaskRunner"/> and the play-process lifecycle events.
/// </para>
/// </summary>
public sealed partial class BuildManager : IDisposable
{
    // ── Fields ─────────────────────────────────────────────────────────────────

    BuildAppSettings settings;
    readonly ILogger logger;
    AssemblySlotManager slotManager;
    readonly SourceFileWatcher sourceWatcher;
    List<SourceFileWatcher> packageSourceWatchers = [];
    readonly object playProcessLock = new();
    bool studioIsActive = true;
    bool isPlaying;
    bool pendingHotReload;
    Process? playProcess;
    bool disposed;
    volatile ReflectionAssembly[] panelUserAssemblies = [];

    // ── Public surface ─────────────────────────────────────────────────────────

    /// <summary>
    /// Background task runner.  Subscribe to <see cref="BuildTaskRunner.TaskStarted"/>,
    /// <see cref="BuildTaskRunner.TaskCompleted"/>, and <see cref="BuildTaskRunner.UiLockChanged"/>
    /// to receive build notifications.
    /// </summary>
    public BuildTaskRunner TaskRunner { get; }

    // ── Play lifecycle events ──────────────────────────────────────────────────

    /// <summary>Raised when a play process starts successfully.</summary>
    public event Action<string>? OnPlayStarted;

    /// <summary>Raised when a play process fails to start.</summary>
    public event Action<string>? OnPlayFailure;

    /// <summary>Raised when a play process stops (either by request or natural exit).</summary>
    public event Action<string>? OnPlayStopped;

    /// <summary>Raised after the active project assemblies are replaced or unloaded.</summary>
    public event Action? UserAssembliesChanged;

    // ── Constructor ────────────────────────────────────────────────────────────

    /// <param name="settings">Initial application settings.</param>
    /// <param name="logger">The logger.</param>
    public BuildManager(IAppSettings settings, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        this.logger = logger;
        TaskRunner = new BuildTaskRunner(logger);
        sourceWatcher = new SourceFileWatcher(logger);

        if (string.IsNullOrWhiteSpace(settings.ProjectAbsoluteDir))
        {
            this.settings = new BuildAppSettings();
            slotManager = new AssemblySlotManager(FallbackSlotRoot(), logger);
        }
        else
        {
            this.settings = LoadSettings(settings);
            slotManager = new AssemblySlotManager(SlotRoot(this.settings), logger);
        }
    }

    // ── Settings ───────────────────────────────────────────────────────────────

    /// <summary>Registers MSBuild defaults.  Call once before the first compilation.</summary>
    public static void MsBuildLocatorRegisterDefaults() => MSBuildLocator.RegisterDefaults();

    /// <summary>
    /// Whether a compile may go on when an editor-only assembly fails to build. A host without the editor's libraries,
    /// such as the command line, sets it so the runtime code still loads.
    /// </summary>
    public bool EditorAssembliesOptional { get; set; }

    /// <summary>Updates project settings (e.g. after the user opens a different project).</summary>
    public void UpdateSettings(IAppSettings newSettings)
    {
        ArgumentNullException.ThrowIfNull(newSettings);
        var updated = LoadSettings(newSettings);
        var currentRoot = string.IsNullOrWhiteSpace(settings.ProjectAbsoluteDir)
            ? FallbackSlotRoot()
            : SlotRoot(settings);
        var updatedRoot = SlotRoot(updated);

        if (!string.Equals(currentRoot, updatedRoot, StringComparison.OrdinalIgnoreCase))
        {
            slotManager.Unload();
            panelUserAssemblies = [];
            slotManager = new AssemblySlotManager(updatedRoot, logger);
            Serializer.ResetOptions();
            UserAssembliesChanged?.Invoke();
        }

        settings = updated;
    }

    // ── Assembly management ────────────────────────────────────────────────────

    /// <summary>The default user assembly: every script outside an assembly definition.</summary>
    public ReflectionAssembly? ActiveUserAssembly => slotManager.LoadedAssembly;

    /// <summary>Every user assembly in force: the default one and one per assembly definition.</summary>
    public IReadOnlyList<ReflectionAssembly> ActiveUserAssemblies => slotManager.UserAssemblies;

    internal IReadOnlyList<ReflectionAssembly> PanelUserAssemblies => panelUserAssemblies;

    internal static HashSet<string> RuntimeBrickAssemblyNames(
        IEnumerable<ProjectAssembly> definitions, string assetsDirectory)
    {
        var root = Path.GetFullPath(assetsDirectory);
        return definitions.Where(assembly => !assembly.EditorOnly && assembly.DefinitionPath is not null
                && OutsideAssets(root, assembly.DefinitionPath))
            .Select(static assembly => assembly.Name).ToHashSet(StringComparer.Ordinal);
    }

    static bool OutsideAssets(string root, string definitionPath)
    {
        var relative = Path.GetRelativePath(root, definitionPath);
        return Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// All assemblies visible to editor discovery: the editor's, the open project's bricks and the user assemblies,
    /// without bricks the open project no longer enables.
    /// </summary>
    public IEnumerable<ReflectionAssembly> LoadedAssemblies =>
        AppDomain.CurrentDomain.GetAssemblies()
            .Where(static assembly => !BrickAssemblies.IsRetired(assembly))
            .Concat(slotManager.LoadedAssemblies)
            .Distinct();

    /// <summary>Indicates whether a user assembly is currently loaded.</summary>
    public bool IsAssemblyLoaded => slotManager.LoadedAssemblyPath is not null;

    // ── Hot-reload / file watching ─────────────────────────────────────────────

    /// <summary>
    /// Starts watching <c>&lt;projectRoot&gt;/Assets</c>, and the project's local and embedded packages, for script
    /// and assembly definition changes.
    /// Each detected change (after debounce) enqueues a <see cref="CompileAndLoadAssemblyAsync"/> task
    /// when the Studio is active; otherwise the recompile is deferred until activation.
    /// </summary>
    public void EnableHotReload()
    {
        if (string.IsNullOrWhiteSpace(settings.ProjectAbsoluteDir))
        {
            logger.LogWarning("Cannot enable hot-reload: project not loaded");
            return;
        }

        sourceWatcher.SourceChanged -= OnSourceChanged;
        sourceWatcher.SourceChanged += OnSourceChanged;
        sourceWatcher.Start(settings.AssetsAbsoluteDir);

        StopPackageSourceWatchers();
        try
        {
            // Store packages never change; local and embedded ones are working copies.
            foreach (var package in ProjectPackages.ResolveOrEmpty(settings.ProjectAbsoluteDir).Where(static p => !p.IsReadOnly))
            {
                var watcher = new SourceFileWatcher(logger);
                watcher.SourceChanged += OnSourceChanged;
                watcher.Start(package.RootPath);
                packageSourceWatchers.Add(watcher);
            }
        }
        catch (MASS4.Bricks.PackageException)
        {
            // ProjectPackages has logged what is missing and what to do.
            logger.LogWarning("The bricks' scripts are not watched until the project's bricks resolve");
        }
    }

    void StopPackageSourceWatchers()
    {
        foreach (var watcher in packageSourceWatchers)
        {
            watcher.SourceChanged -= OnSourceChanged;
            watcher.Dispose();
        }

        packageSourceWatchers = [];
    }

    /// <summary>Stops the source file watcher.</summary>
    public void DisableHotReload()
    {
        sourceWatcher.SourceChanged -= OnSourceChanged;
        sourceWatcher.Stop();
        StopPackageSourceWatchers();
    }

    void OnSourceChanged(string directory)
    {
        if (!studioIsActive)
        {
            pendingHotReload = true;
            logger.LogInformation(
                "Source change detected while Studio is inactive. Recompile deferred for {Directory}",
                directory);
            return;
        }

        if (isPlaying)
        {
            pendingHotReload = true;
            logger.LogInformation(
                "Source change detected during play mode. Recompile deferred for {Directory}. " +
                "Stop play to apply it",
                directory);
            return;
        }

        logger.LogInformation("Hot-reload triggered by change in {Directory}", directory);
        _ = CompileAndLoadAssemblyAsync();
    }

    /// <summary>
    /// Updates whether the Studio window is currently active.
    /// When transitioning back to active, any deferred hot-reload compilation is flushed.
    /// </summary>
    public void SetStudioActive(bool isActive)
    {
        var wasActive = studioIsActive;
        studioIsActive = isActive;

        if (isActive && !wasActive)
        {
            FlushPendingHotReload("Studio reactivated");
        }
    }

    /// <summary>
    /// Updates whether an in-editor play session is running. Recompiles are deferred while playing
    /// and flushed once play stops.
    /// </summary>
    /// <remarks>
    /// Swapping the user assembly mid-session would unload the <see cref="AssemblyLoadContext"/>
    /// that the live scene's components were created from, leaving dangling instances.
    /// </remarks>
    public void SetPlaying(bool playing)
    {
        var wasPlaying = isPlaying;
        isPlaying = playing;

        if (!playing && wasPlaying)
        {
            FlushPendingHotReload("Play stopped");
        }
    }

    void FlushPendingHotReload(string reason)
    {
        if (!pendingHotReload || !studioIsActive || isPlaying)
        {
            return;
        }

        pendingHotReload = false;
        logger.LogInformation("{Reason}. Flushing deferred hot-reload compilation", reason);
        _ = CompileAndLoadAssemblyAsync();
    }

    // ── Compile & Load ─────────────────────────────────────────────────────────

    /// <summary>
    /// Compiles the user project into the inactive slot and, on success, swaps it in.
    /// On failure the currently loaded assembly is preserved.
    /// This operation locks the UI while running.
    /// </summary>
    public Task<BuildTaskStatus> CompileAndLoadAssemblyAsync(bool recreateCsProj = false, bool forceRecompile = false)
    {
        // Retained for source compatibility; project generation is now always safe to repeat.
        _ = recreateCsProj;
        return TaskRunner.EnqueueAsync(new DelegateTask(
            name: "Compile & Load",
            locksUi: true,
            run: async ct =>
            {
                var assemblyPath = await CompileAcceptedAsync(forceRecompile, ct).ConfigureAwait(false);

                var runtimeBricks = RuntimeBrickAssemblyNames(CsProjectGenerator.DiscoverAssemblies(settings).Definitions,
                    settings.AssetsAbsoluteDir);
                if (!slotManager.TrySwapAndLoad(assemblyPath))
                {
                    throw new InvalidOperationException("Assembly swap failed. Previous assembly retained.");
                }

                panelUserAssemblies = [.. slotManager.UserAssemblies
                    .Where(assembly => !runtimeBricks.Contains(assembly.GetName().Name ?? string.Empty))];
                UserAssembliesChanged?.Invoke();

                return $"Loaded: {assemblyPath}";
            }));
    }

    // ── Play ───────────────────────────────────────────────────────────────────

    /// <summary>Indicates whether a play process is currently running.</summary>
    public bool IsPlaying
    {
        get { lock (playProcessLock) { return playProcess is { HasExited: false }; } }
    }

    /// <summary>
    /// Compiles the user code, then builds and launches the play runtime.
    /// </summary>
    public async Task PlayAsync(bool recreateCsProj = true)
    {
        // Retained for source compatibility; project generation is now always safe to repeat.
        _ = recreateCsProj;
        RequireProjectLoaded("play");

        var status = await TaskRunner.EnqueueAsync(new DelegateTask(
            name: "Play",
            locksUi: true,
            run: async _ =>
            {
                StopPlayProcessInternal(notify: false);

                // Compile user library first; pass the DLL path so PlayUserCode can cache the play build
                var userCodeDllPath = await CompileIntoInactiveSlot(forceRecompile: false).ConfigureAwait(false);

                var playUserCode = new PlayUserCode(settings, logger, userCodeDllPath, BuildProfiles.Active(settings));
                var launchResult = await playUserCode.ExecuteWithProcessAsync().ConfigureAwait(false);

                var proc = launchResult.Process;
                proc.EnableRaisingEvents = true;
                proc.Exited += OnPlayProcessExited;

                lock (playProcessLock) { playProcess = proc; }

                return $"Play started (PID {proc.Id}): {launchResult.RuntimePath}";
            })).ConfigureAwait(false);

        if (status.State == BuildTaskState.Succeeded)
        {
            OnPlayStarted?.Invoke(status.Message);
        }
        else
        {
            OnPlayFailure?.Invoke(status.Message);
        }
    }

    /// <summary>Stops the running play process.</summary>
    public void StopPlay() => StopPlayProcessInternal(notify: true);

    /// <summary>Stops the play process during shutdown without surfacing UI events.</summary>
    public void Shutdown() => StopPlayProcessInternal(notify: false);

    // ── Export ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Exports the project into <c>Output/&lt;game&gt;</c>, following the active build profile
    /// or building a client for this machine when none is active.
    /// </summary>
    /// <param name="configuration">
    /// Override the build configuration without an active profile. Defaults to <see cref="BuildConfiguration.Release"/>.
    /// </param>
    /// <param name="install">
    /// Install the build on a device and start it even when the user's settings do not ask for it.
    /// </param>
    /// <param name="cancellationToken">Stops the export.</param>
    /// <param name="step">Receives the name of each step that can take long, as it starts.</param>
    public Task<BuildTaskStatus> ExportAsync(BuildConfiguration configuration = BuildConfiguration.Release,
        bool install = false, CancellationToken cancellationToken = default,
        Action<string>? step = null) =>
        TaskRunner.EnqueueAsync(new DelegateTask(
            name: "Export",
            locksUi: true,
            run: async cancellation =>
            {
                var profile = BuildProfiles.Active(settings);
                var exporter = new ExportUserCode(settings, logger, configuration, profile,
                    deployment: Deployment(profile, install));
                return $"Exported to: {await exporter.ExecuteAsync(cancellation, step).ConfigureAwait(false)}";
            }), cancellationToken);

    /// <summary>Whether the active profile's builds run on a device, so running one means installing it there.</summary>
    public bool ActiveProfileDeploys => BuildPlatforms.For(BuildProfiles.Active(settings)?.Profile).Deploys;

    // The user's standing choice, or a one-off install for the platforms that have devices.
    static BuildDeployment? Deployment(ProjectBuildProfile? profile, bool install)
    {
        var platform = BuildPlatforms.For(profile?.Profile);
        return install && platform.Deploys
            ? new BuildDeployment(null) { Development = true }
            : platform.ConfiguredDeployment;
    }

    /// <summary>
    /// Exports the project with <paramref name="profile"/>, active or not, into <c>Output/&lt;profile&gt;/&lt;game&gt;</c>: what
    /// the Build Profiles window's Build does.
    /// </summary>
    /// <param name="profile">The profile to build.</param>
    public Task<BuildTaskStatus> ExportAsync(ProjectBuildProfile profile) => ExportAsync(profile, install: false);

    /// <summary>Exports a selected profile, optionally building a development player for a connected device.</summary>
    /// <param name="profile">The profile to build.</param>
    /// <param name="install">Build for local iteration and install on a device.</param>
    /// <param name="cancellationToken">Stops the export.</param>
    /// <param name="step">Receives the name of each step that can take long, as it starts.</param>
    /// <returns>The queued build's result.</returns>
    public Task<BuildTaskStatus> ExportAsync(ProjectBuildProfile profile, bool install,
        CancellationToken cancellationToken = default, Action<string>? step = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return TaskRunner.EnqueueAsync(new DelegateTask(
            name: "Export",
            locksUi: true,
            run: async cancellation =>
            {
                var output = Path.Combine(settings.ProjectAbsoluteDir, "Output", profile.Name.SanitizeFilename(' '),
                    settings.TitleToPathFriendly ?? "Game");
                var exporter = new ExportUserCode(settings, logger, profile.Profile.Configuration, profile, output,
                    Deployment(profile, install));
                return $"Exported to: {await exporter.ExecuteAsync(cancellation, step).ConfigureAwait(false)}";
            }), cancellationToken);
    }

    // ── Dispose ────────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;

        DisableHotReload();
        sourceWatcher.Dispose();
        StopPlayProcessInternal(notify: false);
        TaskRunner.Dispose();
        slotManager.Unload();
        panelUserAssemblies = [];
        UserAssembliesChanged?.Invoke();
    }

    // ── Internal helpers ───────────────────────────────────────────────────────

    void StopPlayProcessInternal(bool notify)
    {
        var target = TakeRunningPlayProcess();
        if (target is null)
        {
            NotifyPlayStopped(notify, "Play is not running.");
            return;
        }

        StopProcess(target, notify);
    }

    Process? TakeRunningPlayProcess()
    {
        lock (playProcessLock)
        {
            if (playProcess is { HasExited: false } target)
            {
                return target;
            }

            playProcess = null;
            return null;
        }
    }

    void StopProcess(Process target, bool notify)
    {
        try
        {
            target.Exited -= OnPlayProcessExited;
            target.Kill(entireProcessTree: true);
            target.WaitForExit();
            ClearPlayProcessIfCurrent(target);
            logger.LogInformation("Play process stopped");
            NotifyPlayStopped(notify, "Play stopped.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to stop play process");
            OnPlayFailure?.Invoke("Failed to stop play: " + ex.Message);
        }
        finally
        {
            target.Dispose();
        }
    }

    void ClearPlayProcessIfCurrent(Process target)
    {
        lock (playProcessLock)
        {
            if (ReferenceEquals(playProcess, target))
            {
                playProcess = null;
            }
        }
    }

    void NotifyPlayStopped(bool notify, string message)
    {
        if (notify)
        {
            OnPlayStopped?.Invoke(message);
        }
    }

    void OnPlayProcessExited(object? sender, EventArgs e)
    {
        if (sender is not Process proc)
        {
            return;
        }

        proc.Exited -= OnPlayProcessExited;
        lock (playProcessLock)
        {
            if (ReferenceEquals(playProcess, proc))
            {
                playProcess = null;
            }
        }

        logger.LogInformation("Play process exited with code {Code}", proc.ExitCode);
        OnPlayStopped?.Invoke($"Play process exited with code {proc.ExitCode}.");
        proc.Dispose();
    }

    void RequireProjectLoaded(string operation)
    {
        if (string.IsNullOrWhiteSpace(settings.ProjectAbsoluteDir))
        {
            logger.LogError("Cannot {Operation}: project not loaded, open a project folder first", operation);
            throw new InvalidOperationException($"Cannot {operation}: project not loaded. Open a project folder first.");
        }
    }

    static BuildAppSettings LoadSettings(IAppSettings s) =>
        new BuildAppSettings().Load(s) as BuildAppSettings
        ?? throw new InvalidOperationException("Settings could not be loaded.");

    static string SlotRoot(BuildAppSettings s) =>
        Path.Combine(s.CacheAbsoluteDir, "bin");

    static string FallbackSlotRoot() =>
        Path.Combine(Path.GetTempPath(), "Turian", "bin");

    // ── Inner helper: anonymous task implementation ────────────────────────────

    sealed class DelegateTask(string name, bool locksUi, Func<CancellationToken, Task<string>> run)
        : IBuildTask
    {
        public string Name { get; } = name;
        public bool LocksUi { get; } = locksUi;
        public Task<string> RunAsync(CancellationToken ct) => run(ct);
    }
}

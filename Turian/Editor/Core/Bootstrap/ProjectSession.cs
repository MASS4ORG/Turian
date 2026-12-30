using MASS4.Bricks;

namespace Turian.Editor.Core;

/// <summary>
/// Opens a project into the editor services: loads its settings, points the build manager and the
/// asset catalog at it, and restores the documents that were open last time.
/// </summary>
public sealed partial class ProjectSession(IServiceProvider services, ILogger log) : IBrickApplier, IProjectEditorBricks
{
    IReadOnlyList<ResolvedPackage> enabledBricks = [];

    /// <inheritdoc />
    public IReadOnlyList<ResolvedPackage> EnabledBricks => Volatile.Read(ref enabledBricks);

    /// <summary>The settings of the open project, or null when none has been opened.</summary>
    public AppSettings? Settings { get; private set; }

    /// <summary>
    /// Raised on the thread completing an open, after the project's assemblies loaded and before its documents are
    /// restored, so a shell can put brick contributions in place first.
    /// </summary>
    public event Action? Restoring;

    /// <summary>
    /// Opens the project folder at <paramref name="projectPath"/>, after checking it with
    /// <see cref="ProjectValidator"/> and converting it if it still has a <c>project.data</c>.
    /// </summary>
    /// <param name="projectPath">The project folder, or a file inside it such as an older <c>project.data</c>.</param>
    /// <param name="openScene">An asset id or scene path to open on top of the restored session.</param>
    /// <returns>True if the project was valid and opened.</returns>
    public bool Open(string projectPath, string? openScene = null)
    {
        if (!PrepareOpen(projectPath))
        {
            return false;
        }

        ImportAndCompile();
        CompleteOpen(openScene);
        return true;
    }

    bool PrepareOpen(string projectPath)
    {
        if (!ProjectValidator.Report(ProjectValidator.Validate(projectPath), log))
        {
            return false;
        }

        var directory = SettingsService.ResolveProjectDirectory(projectPath)!;
        var migrated = ProjectSettingsFiles.MigrateLegacyProject(directory);
        if (ProjectSettingsFiles.MigrateToProjectAsset(directory) || migrated)
        {
            ProjectValidator.Report(ProjectValidator.Validate(directory), log);
        }

        if (ProjectSettingsFiles.RecordEngineVersion(directory) is { } previous)
        {
            log.LogInformation("Upgraded the project from Turian {Previous} to {Current}",
                previous.Length == 0 ? "(unrecorded)" : previous, ProjectSettingsFiles.EngineVersionStamp);
        }

        var loaded = SettingsService.Load(directory)!;
        ProjectSettingsLoader.LoadFromSources(loaded);

        SaveSession();
        services.GetRequiredService<BuildManager>().DisableHotReload();
        services.GetRequiredService<AssetImporter>().StopMonitoring();
        var settingsService = services.GetRequiredService<SettingsService>();
        Settings = settingsService.Set(loaded);

        services.GetRequiredService<BuildManager>().UpdateSettings(Settings);
        return true;
    }

    /// <summary>
    /// Closes the open project after saving its session: its documents, watchers, scripts, bricks and catalog all go, so
    /// the window can work on something that is not a project. The caller settles unsaved work first.
    /// </summary>
    public void Close()
    {
        if (IsOpening)
        {
            throw new InvalidOperationException("A project is still opening.");
        }

        if (Settings is null)
        {
            return;
        }

        SaveSession();
        var build = services.GetRequiredService<BuildManager>();
        build.DisableHotReload();
        services.GetRequiredService<AssetImporter>().StopMonitoring();
        Settings = null;
        services.GetRequiredService<SettingsService>().Clear();

        services.GetRequiredService<AssetDatabase>().Clear();
        BrickAssemblies.Enable([]);
        Volatile.Write(ref enabledBricks, []);
        build.UpdateSettings(new AppSettings());
    }

    bool ImportAndCompile(IProgressSink? progress = null, CancellationToken cancellationToken = default)
    {
        progress ??= NullProgressSink.Instance;
        progress.PlanChildren(5);
        using (progress.BeginChild(BackgroundTaskKind.Scan, L("Loading project packages")))
        {
            LoadProjectPackages();
        }

        // Precast bricks' settings types exist now; the scripts' follow with the first assembly swap.
        ReloadSettings();

        RestoreAssetCatalog(services.GetRequiredService<AssetDatabase>(), Settings!, progress);
        var importer = services.GetRequiredService<AssetImporter>();
        importer.ExpectUserTypes();
        bool compiled;
        try
        {
            importer.StartMonitoring(progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            using var phase = progress.BeginChild(BackgroundTaskKind.Compile, L("Compiling scripts"));
            // A recovered start leaves the scripts off until the user fixes them (see RecoveredStart).
            compiled = services.GetService<RecoveredStart>() is null && CompileUserScripts();
            phase.Finish(compiled);
        }
        finally
        {
            importer.UserTypesSettled();
        }

        using (progress.BeginChild(BackgroundTaskKind.Scan, L("Starting file monitoring")))
        {
            services.GetRequiredService<BuildManager>().EnableHotReload();
        }

        return compiled;
    }

    void LoadProjectPackages()
    {
        // The catalog names asset types by full name, and some of those live in bricks' prebuilt assemblies.
        try
        {
            LoadEnabledBricks();
        }
        catch (PackageException)
        {
            // ProjectPackages has logged what is missing and what to do.
            log.LogWarning("The bricks' types are unavailable until the project's bricks resolve");
            BrickAssemblies.Enable([]);
            Volatile.Write(ref enabledBricks, []);
        }
    }

    // Discovery follows the enabled bricks; assemblies of bricks this project leaves out stay loaded but hidden.
    void LoadEnabledBricks()
    {
        var bricks = ProjectPackages.ResolveOrEmpty(Settings!.ProjectAbsoluteDir);
        var content = ProjectPackages.ProjectContent(bricks);
        BrickAssemblies.Load(content, log, Settings.ProjectAbsoluteDir);
        BrickAssemblies.Enable(content);
        Volatile.Write(ref enabledBricks, bricks);
    }

    void CompleteOpen(string? openScene)
    {
        var settings = Settings ?? throw new InvalidOperationException("No project is open.");
        Restoring?.Invoke();
        RestoreSession(settings);
        services.GetService<SceneRecovery>()?.Restore();
        if (openScene is not null)
        {
            OpenAsset(settings, openScene);
        }
    }

    /// <summary>
    /// Points <paramref name="database"/> at the project's catalog, rebuilding it first when the
    /// cached one is damaged.
    /// </summary>
    /// <remarks>
    /// A catalog that exists but will not parse — a zero-byte file left behind by a crash or a
    /// forced reboot mid-write is the usual way this happens — otherwise loads as an empty database,
    /// and the editor opens the project reporting success while every scene comes up with nothing in
    /// it. Recovery is a full reimport rather than a rescan of the <c>.meta</c> files: child assets
    /// such as the individual meshes of a glTF live only in the catalog, so a rescan alone brings
    /// back the top-level assets and leaves those references dangling.
    /// </remarks>
    void RestoreAssetCatalog(AssetDatabase database, AppSettings settings, IProgressSink? progress = null)
    {
        if (database.LoadCatalogFromProject(settings.ProjectAbsoluteDir) is not AssetCatalogLoadStatus.Unreadable)
        {
            return;
        }

        log.LogWarning(
            "The asset catalog of the project {Project} is damaged; reimporting {Assets} to rebuild it",
            Path.GetFileName(Path.TrimEndingDirectorySeparator(settings.ProjectAbsoluteDir)),
            ImportLogNames.Relative(settings.AssetsAbsoluteDir, settings.ProjectAbsoluteDir));

        try
        {
            services.GetRequiredService<AssetImporter>().GenerateMetaFiles(settings.AssetsAbsoluteDir, progress);
            log.LogInformation("Asset catalog rebuilt: {RecordCount} records recovered", database.Assets.Count);
        }
        catch (Exception exception)
        {
            log.LogError(
                exception,
                "Could not rebuild the asset catalog. Scenes will open empty until the project is reimported");
        }
    }

    /// <summary>
    /// Brings the open project in line with its bricks after they changed: loads the prebuilt assemblies of any
    /// new brick, rescans the assets with the current brick folders, and recompiles the scripts. Assemblies of a
    /// removed brick stay loaded until the editor restarts.
    /// </summary>
    /// <exception cref="PackageException">The bricks cannot be resolved.</exception>
    public void ApplyBrickChanges()
    {
        if (Settings is null)
        {
            return;
        }

        ProjectPackages.Invalidate(Settings.ProjectAbsoluteDir);
        LoadEnabledBricks();
        ReloadSettings();
        services.GetRequiredService<AssetImporter>().StartMonitoring();

        // After a recovered start the scripts stay off until one loads, so a brick change must not start them (see RecoveredStart).
        var build = services.GetRequiredService<BuildManager>();
        if (services.GetService<RecoveredStart>() is null || build.IsAssemblyLoaded)
        {
            _ = RecompileScripts();
        }
    }

    /// <summary>
    /// Creates a project scaffold at <paramref name="projectDirectory"/> and opens it.
    /// </summary>
    /// <remarks>
    /// The scaffold is awaited inline rather than handed to the background runner: it is a handful of
    /// small writes, and the project has to exist before <see cref="Open"/> can be told about it.
    /// </remarks>
    /// <param name="projectDirectory">The folder to create the project in. It need not exist yet.</param>
    /// <returns>True when the scaffold was written and the project opened.</returns>
    public bool Create(string projectDirectory)
    {
        var created = services.GetRequiredService<ProjectBootstrapper>()
            .CreateAsync(projectDirectory).GetAwaiter().GetResult();

        if (created is not null)
        {
            return Open(created);
        }

        log.LogError("Could not create a project at {Directory}", projectDirectory);
        return false;
    }

    /// <summary>
    /// Compiles the project's scripts and swaps the user assembly in, tracked as a background task
    /// holding <see cref="EditorLocks.Scripts"/>. Safe to call repeatedly: a request arriving while a
    /// compile is in flight coalesces into a single rerun.
    /// </summary>
    /// <returns>The id of the compile task.</returns>
    public long RecompileScripts()
    {
        var build = services.GetRequiredService<BuildManager>();

        return services.GetRequiredService<BackgroundTaskRunner>().RunWithResult(
            new BackgroundTaskSpec
            {
                Label = L("Compile scripts"),
                Kind = BackgroundTaskKind.Compile,
                Locks = EditorLocks.Scripts,
                BlocksUi = true,
                Policy = DuplicatePolicy.Coalesce,
            },
            async (progress, _) =>
            {
                progress.Report(0, L("Building user assembly"));
                var status = await build.CompileAndLoadAssemblyAsync().ConfigureAwait(false);
                progress.Report(status.State == BuildTaskState.Succeeded ? 1 : 0, status.Message);
                return new BackgroundTaskResult(status.State == BuildTaskState.Succeeded, status.Message);
            });
    }

    /// <summary>
    /// Reads the project's settings again. The open reads them before the bricks' and the scripts' types exist, so a
    /// settings asset of one of those types is skipped until this runs.
    /// </summary>
    public void ReloadSettings()
    {
        if (Settings is { } project)
        {
            ProjectSettingsLoader.LoadFromSources(project);
        }
    }

    /// <summary>Writes the open documents to the project's session file.</summary>
    public void SaveSession()
    {
        if (Settings is null)
        {
            return;
        }

        var workspace = services.GetRequiredService<AssetWorkspace>();
        services.GetRequiredService<WorkspaceSessionStore>()
            .Save(Settings.ProjectAbsoluteDir, workspace.Capture());
    }

    /// <summary>Opens the configured startup scene, or the first prefab in the asset catalog.</summary>
    /// <returns><c>true</c> when a scene was resolved and opened.</returns>
    public bool OpenStartupScene()
    {
        if (Settings is null)
        {
            return false;
        }

        var reference = Settings.Get<PlayerSettings>().StartupScene?.AssetId;
        if (reference is not null && reference.Value != Guid.Empty)
        {
            OpenAsset(Settings, reference.Value.ToString());
            return services.GetRequiredService<SceneTreeController>().CurrentSceneRoot is not null;
        }

        var firstScene = services.GetRequiredService<AssetDatabase>().GetAssetsSnapshot()
            .Select(AssetReferenceQuery.CreateAsset)
            .OfType<Prefab>()
            .OrderBy(asset => asset.RelativePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (firstScene is null)
        {
            return false;
        }

        services.GetRequiredService<AssetWorkspace>().Open(firstScene);
        LogOpenedScene(firstScene);
        return true;
    }

    bool CompileUserScripts()
    {
        var id = RecompileScripts();
        var tasks = services.GetRequiredService<BackgroundTaskManager>();

        // Opening blocks on this rather than racing it: every scene read after this point needs the
        // component types it defines.
        while (tasks.Get(id) is { IsActive: true })
        {
            Thread.Sleep(25);
        }

        if (tasks.Get(id) is { Status: BackgroundTaskStatus.Failed })
        {
            log.LogWarning(services.GetRequiredService<BuildManager>().IsAssemblyLoaded
                ? "The new scripts were not loaded; the previous ones stay active. Fix the errors in Output, then recompile scripts"
                : "User scripts are unavailable, as are the editors of bricks compiled with them. "
                + "Fix the errors in Output, then recompile scripts");
        }

        return tasks.Get(id) is { Status: BackgroundTaskStatus.Completed };
    }

    void RestoreSession(AppSettings settings)
    {
        var session = services.GetRequiredService<WorkspaceSessionStore>().Load(settings.ProjectAbsoluteDir);
        var database = services.GetRequiredService<AssetDatabase>();
        var workspace = services.GetRequiredService<AssetWorkspace>();

        foreach (var assetId in session.OpenAssetIds)
        {
            if (Resolve(database, assetId) is not { } asset)
            {
                log.LogWarning("Asset {AssetId} from the last session is no longer in the catalog", assetId);
                continue;
            }

            workspace.Open(asset);
        }

        foreach (var file in session.OpenFiles ?? [])
        {
            workspace.Open(Path.Combine(settings.ProjectAbsoluteDir, file));
        }

        if (session.ActiveFile is { } activeFile)
        {
            workspace.Open(Path.Combine(settings.ProjectAbsoluteDir, activeFile));
        }
        else if (session.ActiveAssetId is { } activeId && Resolve(database, activeId) is { } active)
        {
            workspace.Open(active);
        }
    }

    void OpenAsset(AppSettings settings, string reference)
    {
        var database = services.GetRequiredService<AssetDatabase>();

        var asset = Guid.TryParse(reference, out var assetId)
            ? Resolve(database, assetId)
            : ResolveByPath(database, settings, reference);

        if (asset is null)
        {
            log.LogWarning("Could not resolve {Reference} to an asset in this project", reference);
            return;
        }

        services.GetRequiredService<AssetWorkspace>().Open(asset);
        LogOpenedScene(asset);
    }

    void LogOpenedScene(Asset asset)
    {
        var root = services.GetRequiredService<SceneTreeController>().CurrentSceneRoot;
        if (root is null)
        {
            log.LogDebug("Opened {Asset}", asset.DisplayName);
        }
        else
        {
            log.LogDebug("Loaded scene {Scene} with {Children} child node(s)", root.Name, root.Children.Count);
        }
    }

    static Asset? Resolve(AssetDatabase database, Guid assetId) =>
        database.TryGetAsset(assetId, out var record) && record is not null
            ? AssetReferenceQuery.CreateAsset(record)
            : null;

    static Asset? ResolveByPath(AssetDatabase database, AppSettings settings, string reference)
    {
        var absolute = Path.GetFullPath(reference, settings.ProjectAbsoluteDir);

        return database.GetAssetsSnapshot()
            .Select(AssetReferenceQuery.CreateAsset)
            .FirstOrDefault(asset => asset is not null && SamePath(settings, asset, absolute));
    }

    static bool SamePath(AppSettings settings, Asset asset, string absolute) =>
        string.Equals(
            Path.GetFullPath(Path.Combine(settings.ProjectAbsoluteDir, asset.RelativePath)),
            absolute,
            StringComparison.OrdinalIgnoreCase);
}

namespace Turian.Editor.Core;

/// <summary>
/// Scans the project's asset folder, generates meta files, imports source assets into the cache,
/// keeps the asset database in sync, monitors file changes, and publishes change notifications
/// for Studio panels.
/// </summary>
[InternalService(InternalServiceLifetime.Singleton)]
public sealed partial class AssetImporter : IDisposable
{
    static readonly string[] IgnoredExtensions =
    [
        ".cs",   // source code lives in Assets/ but is compiled, not imported as an asset
        ".tmp",
        ".temp",
        ".bak"
    ];

    const string cacheDirectoryName = ".Cache";
    const string cacheAssetsDirectoryName = "Assets";
    const string cacheByGuidDirectoryName = "by-guid";
    const string importManifestFileName = "import.json";
    const string childAssetsDirectoryName = "children";
    const int pipelineVersion = 2;
    const int importProgressInterval = 25;
    const int parallelImportThreshold = 8;

    readonly ILogger logger;
    readonly AssetDatabase assetDatabase;
    readonly SettingsService settingsService;
    List<IAssetImporter> assetImporters;
    int importerAssemblyStamp;
    readonly object syncRoot = new();
    readonly Lock batchLock = new();

    AssetFolderWatcher? folderWatcher;
    List<AssetFolderWatcher> packageWatchers = [];
    IReadOnlyList<(string Root, bool ReadOnly)> packageRoots = [];
    IReadOnlyDictionary<string, IReadOnlyList<string>> bakeFolders = new Dictionary<string, IReadOnlyList<string>>();
    PackageImportOverrides importOverrides = new();
    List<(Asset Asset, string SourcePath)>? pendingBatch;
    string? projectRootPath;
    string? assetsRootPath;
    string? cacheRootPath;
    string? cacheAssetsRootPath;
    int mountedBakes;
    bool disposed;

    /// <summary>
    /// Raised after the asset folder content has changed and the importer has refreshed its state.
    /// </summary>
    public event Action? AssetsChanged;

    /// <summary>
    /// Initializes a new instance of the <see cref="AssetImporter"/> class.
    /// </summary>
    /// <param name="logger">The logger import progress is reported through.</param>
    /// <param name="assetDatabase">The database imported assets are registered in.</param>
    /// <param name="settingsService">The project settings naming the assets folder.</param>
    /// <param name="build">Supplies user assemblies that may add importers; without one only the app domain's are used.</param>
    public AssetImporter(
        ILogger logger,
        AssetDatabase assetDatabase,
        SettingsService settingsService,
        BuildManager? build = null)
    {
        this.build = build;
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(assetDatabase);
        ArgumentNullException.ThrowIfNull(settingsService);

        this.logger = logger;
        this.assetDatabase = assetDatabase;
        this.settingsService = settingsService;

        assetImporters = BuildImporterList();
        if (build is not null)
        {
            build.UserAssembliesChanged += ImportDeferredAfterCompile;
        }

        if (this.settingsService is { HasSettings: true, Settings: not null })
        {
            InitializeForAssetsRoot(this.settingsService.Settings.AssetsAbsoluteDir);
        }
    }

    /// <summary>
    /// Generates missing meta files, imports all assets into the cache,
    /// and rebuilds the asset database.
    /// </summary>
    /// <param name="assetFolderPath">Project or package folder to scan.</param>
    /// <param name="progress">Receives import phases and item counts.</param>
    /// <param name="force">Imports every asset again instead of reusing its cache, bar brick bakes and read-only ones.</param>
    /// <param name="cancellationToken">Cancels the scan between assets while keeping the persisted cache consistent.</param>
    public void GenerateMetaFiles(string assetFolderPath, IProgressSink? progress = null, bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(assetFolderPath) || !Directory.Exists(assetFolderPath))
        {
            logger.LogWarning(
                "The specified asset folder does not exist: {AssetFolderPath}", DisplayPath(assetFolderPath));
            return;
        }

        lock (syncRoot)
        {
            InitializePaths(assetFolderPath);
            ScanFolderBatched(assetFolderPath, progress, force, cancellationToken);
        }

        NotifyAssetsChanged();
    }

    /// <summary>
    /// Runs <see cref="GenerateMetaFiles"/> on a background thread so a large project does not
    /// block the caller. Progress is reported through the logger.
    /// </summary>
    /// <param name="assetFolderPath">The absolute path of the project's asset folder.</param>
    /// <param name="progress">Receives import phases and item counts.</param>
    /// <param name="force">Imports every asset again instead of reusing its cache.</param>
    /// <param name="cancellationToken">Cancels the scan between assets while keeping the persisted cache consistent.</param>
    public Task GenerateMetaFilesAsync(string assetFolderPath, IProgressSink? progress = null, bool force = false,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => GenerateMetaFiles(assetFolderPath, progress, force, cancellationToken), cancellationToken);

    /// <summary>
    /// Starts monitoring the currently loaded project's asset folder.
    /// </summary>
    /// <param name="progress">Receives import phases and item counts when the project is scanned.</param>
    /// <param name="cancellationToken">Cancels the initial scan between assets while keeping the persisted cache consistent.</param>
    public void StartMonitoring(IProgressSink? progress = null, CancellationToken cancellationToken = default)
    {
        if (settingsService.Settings is null)
        {
            logger.LogWarning("Asset monitoring requested before project settings were loaded");
            return;
        }

        InitializeForAssetsRoot(settingsService.Settings.AssetsAbsoluteDir, progress, cancellationToken);
    }

    /// <summary>
    /// Runs <see cref="StartMonitoring"/> on a background thread so opening a project does not
    /// block the caller while its assets are imported. Progress is reported through the logger.
    /// </summary>
    public Task StartMonitoringAsync(IProgressSink? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => StartMonitoring(progress, cancellationToken), cancellationToken);

    /// <summary>
    /// Stops monitoring the asset folder.
    /// </summary>
    public void StopMonitoring()
    {
        lock (syncRoot)
        {
            folderWatcher?.Stop();
        }
    }

    /// <summary>
    /// The importer that owns a source file, which is the one whose import settings the inspector
    /// draws. Null when nothing claims it, such as a file the scan ignores.
    /// </summary>
    /// <param name="filePath">Absolute path of the source file.</param>
    /// <returns>The importer, or null.</returns>
    public IAssetImporter? ImporterFor(string filePath) =>
        string.IsNullOrWhiteSpace(filePath) || ShouldIgnorePath(filePath)
            ? null
            : assetImporters.FirstOrDefault(candidate => candidate.IsValid(filePath));

    readonly BuildManager? build;

    IEnumerable<ReflectionAssembly> LoadedAssemblies => build?.LoadedAssemblies ?? AppDomain.CurrentDomain.GetAssemblies();

    /// <summary>Rebuilds the importer list when assemblies have loaded since it was made.</summary>
    internal void RefreshImporters()
    {
        if (ImporterAssemblyStamp() != importerAssemblyStamp)
        {
            assetImporters = BuildImporterList();
        }
    }

    // Loaded assemblies never unload, so a brick the project stops using must also change the stamp.
    int ImporterAssemblyStamp() => HashCode.Combine(LoadedAssemblies.Count(), LoadedAssemblies.Count(BrickAssemblies.IsRetired));

    List<IAssetImporter> BuildImporterList()
    {
        importerAssemblyStamp = ImporterAssemblyStamp();
        return [.. LoadedAssemblies
            .Where(static assembly => !BrickAssemblies.IsRetired(assembly))
            .SelectMany(static assembly => GetLoadableTypes(assembly))
            .Where(static type =>
                typeof(IAssetImporter).IsAssignableFrom(type)
                && type is { IsInterface: false, IsAbstract: false })
            .Select(static type => new
            {
                Type = type,
                IsLastResort = type.GetCustomAttributes(typeof(DefaultOptionAttribute), false).Length > 0
            })
            .OrderBy(static item => item.IsLastResort)
            .ThenBy(static item => item.Type == typeof(GenericAssetImporter))
            .Select(static item => Activator.CreateInstance(item.Type) as IAssetImporter)
            .Where(static importer => importer is not null)
            .Cast<IAssetImporter>()];
    }

    static IEnumerable<Type> GetLoadableTypes(ReflectionAssembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }

    void InitializeForAssetsRoot(string assetFolderPath, IProgressSink? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!HasAssetsFolder(assetFolderPath))
        {
            return;
        }

        lock (syncRoot)
        {
            if (folderWatcher is { IsWatching: true }
                && string.Equals(assetsRootPath, Path.GetFullPath(assetFolderPath), StringComparison.Ordinal))
            {
                return;
            }

            InitializePaths(assetFolderPath);

            ScanFolderBatched(assetsRootPath!, progress, cancellationToken: cancellationToken);

            folderWatcher?.Dispose();
            folderWatcher = new AssetFolderWatcher(logger, this);
            folderWatcher.Start(assetsRootPath!);

            // Store packages never change; a local or embedded package is someone's working copy.
            packageWatchers.ForEach(static watcher => watcher.Dispose());
            packageWatchers = [.. packageRoots.Where(static p => !p.ReadOnly).Select(p =>
            {
                var watcher = new AssetFolderWatcher(logger, this);
                watcher.Start(p.Root);
                return watcher;
            })];
        }

        NotifyAssetsChanged();
    }

    bool HasAssetsFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (Directory.Exists(path))
        {
            return true;
        }

        logger.LogWarning(
            "Unable to initialize asset importer. Asset folder does not exist: {AssetFolderPath}", DisplayPath(path));
        return false;
    }

    void InitializePaths(string assetFolderPath)
    {
        assetsRootPath = Path.GetFullPath(assetFolderPath);
        projectRootPath = Directory.GetParent(assetsRootPath)?.FullName
            ?? throw new InvalidOperationException("Unable to determine project root from Assets path.");
        cacheRootPath = Path.Combine(projectRootPath, cacheDirectoryName);
        cacheAssetsRootPath = Path.Combine(cacheRootPath, cacheAssetsDirectoryName);
        Directory.CreateDirectory(cacheAssetsRootPath);

        InitializePackages(projectRootPath);
    }

    void InitializePackages(string projectRoot)
    {
        try
        {
            importOverrides = PackageImportOverrides.Load(projectRoot);
            var packages = ProjectPackages.ProjectContent(ProjectPackages.ResolveOrEmpty(projectRoot));
            packageRoots = [.. packages.Select(static p => (Path.GetFullPath(p.RootPath), p.IsReadOnly))];
            bakeFolders = packages.ToDictionary(static p => Path.GetFullPath(p.RootPath),
                static p => MASS4.Bricks.BrickLayout.PathsOf(Path.GetFullPath(p.RootPath), p.Manifest, MASS4.Bricks.BrickLayout.Bake));

            // A brick's importers live in its prebuilt editor assembly, which may have loaded since the list was built.
            BrickAssemblies.Load(packages, logger, projectRoot);
            RefreshImporters();
        }
        catch (MASS4.Bricks.PackageException)
        {
            // ProjectPackages has logged what is missing and what to do.
            logger.LogWarning("The bricks' assets are left out until the project's bricks resolve");
            packageRoots = [];
            bakeFolders = new Dictionary<string, IReadOnlyList<string>>();
        }

        assetDatabase.SetPackageRoots(projectRoot, packageRoots.Select(static p => p.Root));
    }

    /// <summary>
    /// Imports every file under <paramref name="folderPath"/>, then rebuilds the database,
    /// registers the child assets and persists the catalog once for the whole scan.
    /// </summary>
    void ScanFolderBatched(string folderPath, IProgressSink? progress = null, bool force = false,
        CancellationToken cancellationToken = default)
    {
        progress ??= NullProgressSink.Instance;
        ImportTiming.Reset();
        var scanStarted = ImportTiming.Begin();
        SeedDatabaseFromCatalog();
        // A full scan of the project covers its packages too.
        var files = Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories)
            .Concat(string.Equals(folderPath, assetsRootPath, StringComparison.Ordinal)
                ? packageRoots.Where(p => Directory.Exists(p.Root))
                    .SelectMany(p => Directory.GetFiles(p.Root, "*", SearchOption.AllDirectories)
                        .Where(file => !AssetDatabase.IsInTildeFolder(file, p.Root)))
                : [])
            .ToArray();
        var batch = new List<(Asset Asset, string SourcePath)>();

        logger.LogInformation(
            "Checking {FileCount} asset files in {FolderPath}", files.Length, DisplayPath(folderPath));

        var cancelled = false;
        pendingBatch = batch;
        try
        {
            using (var phase = progress.BeginChild(BackgroundTaskKind.Scan, L("Checking assets")))
            {
                cancelled = !ImportFiles(files, phase, force, cancellationToken);
                if (!cancelled)
                {
                    TrashOrphanedMetas(folderPath);
                }
            }

            // The batch stays open here: a model reconfiguring its textures reimports them, and an
            // immediate rebuild would reseed the database from the on-disk catalog, discarding the
            // children registered so far. Those reimports append to the batch and are handled below.
            using (var phase = progress.BeginChild(BackgroundTaskKind.Import, L("Indexing assets")))
            {
                if (cancelled)
                {
                    RebuildDatabase();
                }
                else
                {
                    cancelled = !IndexImportedAssets(batch, phase, cancellationToken);
                }
            }
        }
        finally
        {
            pendingBatch = null;
            PersistCacheCatalog();
        }

        logger.LogInformation("Asset scan finished: {ChangedCount} changed or unindexed assets from {FolderPath}",
            batch.Count, DisplayPath(folderPath));
        if (mountedBakes > 0)
        {
            logger.LogInformation("Mounted {Count} baked import(s) from bake twins instead of importing them", mountedBakes);
            mountedBakes = 0;
        }
        ReportTextureCacheSize();
        ImportTiming.End("scan.total", scanStarted);
        ImportTiming.LogTable(logger);

        if (cancelled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new OperationCanceledException("Asset import cancelled.");
        }
    }

    static bool IsCancellationRequested(IProgressSink progress, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested || progress.IsCancelled;

    bool ImportFiles(string[] files, IProgressSink progress, bool force = false,
        CancellationToken cancellationToken = default)
    {
        progress.Units(0, files.Length);
        if (files.Length < parallelImportThreshold)
        {
            for (var i = 0; i < files.Length; i++)
            {
                if (IsCancellationRequested(progress, cancellationToken))
                {
                    return false;
                }

                progress.Report(0, Path.GetFileName(files[i]));
                EnsureAssetImported(files[i], overwriteExisting: false, force);
                progress.Units(i + 1, files.Length);
                if ((i + 1) % importProgressInterval == 0 || i + 1 == files.Length)
                {
                    logger.LogDebug("Asset scan: {Checked}/{FileCount} files", i + 1, files.Length);
                }
            }

            return true;
        }

        var completed = 0;
        var cancelled = false;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, (file, loopState) =>
        {
            if (IsCancellationRequested(progress, cancellationToken))
            {
                Volatile.Write(ref cancelled, true);
                loopState.Stop();
                return;
            }

            var fileName = Path.GetFileName(file);
            lock (batchLock)
            {
                progress.Report(0, fileName);
            }

            EnsureAssetImported(file, overwriteExisting: false, force);
            var done = Interlocked.Increment(ref completed);
            lock (batchLock)
            {
                progress.Units(done, files.Length);
            }

            if (done % importProgressInterval == 0 || done == files.Length)
            {
                logger.LogDebug("Asset scan: {Checked}/{FileCount} files", done, files.Length);
            }
        });

        return !cancelled && !IsCancellationRequested(progress, cancellationToken);
    }

    bool IndexImportedAssets(List<(Asset Asset, string SourcePath)> batch, IProgressSink progress,
        CancellationToken cancellationToken = default)
    {
        RebuildDatabase();
        progress.Units(0, batch.Count);
        for (var i = 0; i < batch.Count; i++)
        {
            if (IsCancellationRequested(progress, cancellationToken))
            {
                return false;
            }

            var (asset, sourcePath) = batch[i];
            progress.Report(0, Path.GetFileName(sourcePath));
            var started = ImportTiming.Begin();
            RegisterChildAssets(asset, sourcePath);
            ImportTiming.End("import.child_assets", started);
            RefreshPrefabComponentIndex(asset, ResolveImportedPrimaryPath(asset.Id));
            SaveIndexStamp(asset.Id);
            progress.Units(i + 1, batch.Count);
        }

        return true;
    }

    /// <summary>
    /// Logs how much cache the baked texture artifacts occupy. This is the on-disk figure, which
    /// is also what the GPU uploads: the artifacts hold exactly the blocks it samples, already
    /// capped by <see cref="TextureImportSettings.MaxResolution"/>.
    /// </summary>
    void ReportTextureCacheSize()
    {
        long bytes = 0;
        var count = 0;

        foreach (var record in assetDatabase.Assets.Values)
        {
            if (record.AssetTypeName != typeof(TextureAsset).FullName)
            {
                continue;
            }

            foreach (var artifact in record.TargetArtifacts.Values)
            {
                var path = Path.Combine(record.ProjectRootPath, artifact);
                if (!File.Exists(path))
                {
                    continue;
                }

                bytes += new FileInfo(path).Length;
                count++;
            }
        }

        if (count == 0)
        {
            return;
        }

        logger.LogInformation(
            "Texture cache: {Megabytes} MiB across {Count} baked textures",
            (bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture),
            count);
    }

    void OnWatcherCreated(FileSystemEventArgs e)
    {
        lock (syncRoot)
        {
            if (disposed)
            {
                return;
            }

            if (ShouldIgnorePath(e.FullPath))
            {
                return;
            }

            if (Directory.Exists(e.FullPath))
            {
                ScanFolderBatched(e.FullPath);
                NotifyAssetsChanged();
                return;
            }

            if (IsMetaFilePath(e.FullPath))
            {
                if (File.Exists(e.FullPath))
                {
                    RegisterExistingMetaFile(e.FullPath);
                    NotifyAssetsChanged();
                }

                return;
            }

            EnsureAssetImported(e.FullPath, overwriteExisting: false);
        }
    }

    void OnWatcherChanged(FileSystemEventArgs e)
    {
        lock (syncRoot)
        {
            if (disposed)
            {
                return;
            }

            if (ShouldIgnorePath(e.FullPath))
            {
                return;
            }

            if (Directory.Exists(e.FullPath))
            {
                return;
            }

            if (IsMetaFilePath(e.FullPath))
            {
                if (File.Exists(e.FullPath))
                {
                    RegisterExistingMetaFile(e.FullPath);
                    NotifyAssetsChanged();
                }

                return;
            }

            EnsureAssetImported(e.FullPath, overwriteExisting: true);
        }
    }

    void OnWatcherDeleted(FileSystemEventArgs e)
    {
        lock (syncRoot)
        {
            if (disposed)
            {
                return;
            }

            if (IsMetaFilePath(e.FullPath))
            {
                if (ShouldIgnoreMetaPath(e.FullPath))
                {
                    return;
                }

                HandleDeletedMeta(e.FullPath);
                return;
            }

            if (ShouldIgnorePath(e.FullPath))
            {
                return;
            }

            HandleDeletedAsset(e.FullPath);
        }
    }

    void OnWatcherRenamed(RenamedEventArgs e)
    {
        lock (syncRoot)
        {
            if (disposed)
            {
                return;
            }

            if (!ShouldHandleRename(e.OldFullPath, e.FullPath))
            {
                return;
            }

            HandleRenamedPath(e.OldFullPath, e.FullPath);
        }

        NotifyAssetsChanged();
    }

    bool ShouldHandleRename(string oldPath, string newPath)
    {
        var oldUnderRoot = IsUnderAssetsRoot(oldPath) || PackageRootOf(oldPath) is not null;
        var newUnderRoot = IsUnderAssetsRoot(newPath) || PackageRootOf(newPath) is not null;

        return oldUnderRoot || newUnderRoot;
    }

    void HandleRenamedPath(string oldPath, string newPath)
    {
        if (Directory.Exists(newPath))
        {
            ScanFolderBatched(newPath);
            return;
        }

        if (IsMetaFilePath(oldPath) || IsMetaFilePath(newPath))
        {
            RebuildDatabase();
            return;
        }

        // Editors save by renaming the file to a temporary name and writing a new one: the asset has not moved.
        if (HasIgnoredExtension(newPath))
        {
            return;
        }

        var oldMetaPath = GetMetaFilePath(oldPath);
        var newMetaPath = GetMetaFilePath(newPath);

        if (File.Exists(oldMetaPath) && !File.Exists(newMetaPath))
        {
            var destinationDirectory = Path.GetDirectoryName(newMetaPath);
            if (!string.IsNullOrWhiteSpace(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            File.Move(oldMetaPath, newMetaPath);
        }

        if (File.Exists(newPath))
        {
            EnsureAssetImported(newPath, overwriteExisting: true);
        }

        if (File.Exists(oldPath) && !File.Exists(newPath))
        {
            CleanupImportedArtifactsForAssetPath(oldPath);
        }

        RebuildDatabase();
    }

    void HandleDeletedAsset(string assetPath)
    {
        var metaPath = GetMetaFilePath(assetPath);

        CleanupImportedArtifactsForAssetPath(assetPath);
        DeleteMetaFile(metaPath);

        RebuildDatabase();
        PersistCacheCatalog();
        NotifyAssetsChanged();
    }

    void HandleDeletedMeta(string metaPath)
    {
        CleanupImportedArtifactsForMetaPath(metaPath);
        RebuildDatabase();
        PersistCacheCatalog();
        NotifyAssetsChanged();
    }

}

namespace Turian.Engine.Core;

public sealed partial class AssetDatabase
{
    const string contentFolder = "Content";

    // A built game's assets by path hash, and the folder hash of each; empty while the database indexes a project.
    Dictionary<ulong, Guid> pathHashes = [];
    Dictionary<Guid, ulong> folderHashes = [];

    /// <summary>Whether a content root holds a built game's packages.</summary>
    /// <param name="content">The content root.</param>
    /// <returns><c>true</c> when it has a package to read a catalog from.</returns>
    internal static bool HasRuntimeCatalog(IContentDirectory content) =>
        content.List(contentFolder, OapFormat.FileExtension).Count > 0;

    /// <summary>
    /// Loads the catalogs of an exported game's packages and replaces the current database contents.
    /// </summary>
    /// <param name="runtimeRootPath">The absolute exported runtime root path.</param>
    public void LoadRuntimeCatalog(string runtimeRootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeRootPath);
        LoadRuntimeCatalog(new FileContentDirectory(runtimeRootPath));
    }

    /// <summary>
    /// Loads the catalogs inside a built game's packages, then those of its overlays, and replaces the current
    /// database contents; the records' payloads are then read through <paramref name="content"/>.
    /// </summary>
    /// <param name="content">The game's content root, holding its packages in <c>Content</c>.</param>
    public void LoadRuntimeCatalog(IContentDirectory content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var packages = content.List(contentFolder, OapFormat.FileExtension);
        var catalog = new MountedCatalog(content);
        foreach (var package in packages)
        {
            catalog.Add(package, route: package, overlay: false);
        }

        // Overlays mount over every package, so any of them reaches the assets an overlay adds.
        foreach (var overlay in packages.Count == 0 ? [] : content.List(OapMountSet.OverlaysOf(packages[0]), OapFormat.FileExtension))
        {
            catalog.Add(overlay, packages[0], overlay: true);
        }

        Use(catalog);
    }

    /// <summary>
    /// Loads only the catalogs of explicitly selected packages, as <see cref="OapMountSet.ForPackages"/> mounts them.
    /// </summary>
    /// <param name="content">The location containing the packages.</param>
    /// <param name="baseFirstPackages">The package paths, base first; a later one wins.</param>
    public void LoadRuntimeCatalog(IContentDirectory content, IReadOnlyList<string> baseFirstPackages)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(baseFirstPackages);
        var catalog = new MountedCatalog(content);
        foreach (var package in baseFirstPackages)
        {
            catalog.Add(package, baseFirstPackages[0], overlay: true);
        }

        Use(catalog);
    }

    /// <summary>
    /// Finds an asset by the project path of its source, ignoring case and the kind of slash. This also works in a
    /// built game, which ships hashes in place of paths; comparing <see cref="AssetRecord.SourceRelativePath"/> does not.
    /// </summary>
    /// <param name="path">The path from the project root, such as <c>Assets/Fonts/title.ttf</c>.</param>
    /// <returns>The asset's record, or <c>null</c>.</returns>
    public AssetRecord? FindByPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        lock (syncRoot)
        {
            return Content is null ? FindSource(path) : FindHash(RuntimeCatalog.HashPath(path));
        }
    }

    /// <summary>Finds an asset by a path relative to the folder of another asset's source.</summary>
    /// <param name="assetId">The asset whose folder the path starts from, such as a document.</param>
    /// <param name="path">The path below that folder, such as <c>menu.pss</c>.</param>
    /// <returns>The asset's record, or <c>null</c>.</returns>
    public AssetRecord? FindBeside(Guid assetId, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        lock (syncRoot)
        {
            if (Content is not null)
            {
                return folderHashes.TryGetValue(assetId, out var folder) ? FindHash(RuntimeCatalog.HashPath(folder, path)) : null;
            }

            if (!Assets.TryGetValue(assetId, out var asset))
            {
                return null;
            }

            var source = ContentPath(asset.SourceRelativePath);
            return FindSource(source[..(source.LastIndexOf('/') + 1)] + path);
        }
    }

    AssetRecord? FindHash(ulong hash) =>
        pathHashes.TryGetValue(hash, out var id) && Assets.TryGetValue(id, out var record) ? CloneRecord(record) : null;

    AssetRecord? FindSource(string path)
    {
        var normalized = ContentPath(path);
        return Assets.Values.FirstOrDefault(record => record.ParentAssetId == Guid.Empty &&
            string.Equals(ContentPath(record.SourceRelativePath), normalized, StringComparison.OrdinalIgnoreCase))
            is { } found ? CloneRecord(found) : null;
    }

    void Use(MountedCatalog catalog)
    {
        lock (syncRoot)
        {
            Assets = catalog.Records;
            pathHashes = catalog.Paths;
            folderHashes = catalog.Folders;
            Content = catalog.Content;
        }
    }

    // The catalogs of the packages mounted together, merged into one set of records.
    sealed class MountedCatalog(IContentDirectory content)
    {
        internal IContentDirectory Content => content;

        internal Dictionary<Guid, AssetRecord> Records { get; } = [];

        internal Dictionary<ulong, Guid> Paths { get; } = [];

        internal Dictionary<Guid, ulong> Folders { get; } = [];

        // An overlay describes the assets it replaces, which stay reached through their own package.
        internal void Add(string package, string route, bool overlay)
        {
            foreach (var asset in Read(package))
            {
                var known = Records.GetValueOrDefault(asset.Id);
                if (known is not null && !overlay)
                {
                    continue;
                }

                var source = known?.ImportedRelativePath ?? route;
                Records[asset.Id] = new AssetRecord
                {
                    AssetId = asset.Id,
                    ProjectRootPath = content.Id,
                    AssetTypeName = asset.Type,
                    DataAssetPayloadTypeId = asset.PayloadType,
                    Labels = asset.Labels ?? [],
                    SourceRelativePath = asset.Extension ?? string.Empty,
                    PrimaryContentKey = AssetRecord.CreatePrimaryContentKey(asset.Id),
                    ImportedRelativePath = source,
                    StorageKind = AssetStorageKind.Oap,
                    Artifacts = [source],
                };
                if (asset.Path != 0)
                {
                    Paths[asset.Path] = asset.Id;
                    Folders[asset.Id] = asset.Folder;
                }
            }
        }

        List<RuntimeCatalogAsset> Read(string package)
        {
            try
            {
                using var reader = OapMountSet.OpenReader(content.Open(package));
                return RuntimeCatalog.Read(reader)?.Assets ?? [];
            }
            catch (Exception exception) when (exception is OapException or InvalidDataException
                                                  or JsonException or IOException)
            {
                Log.Logger.LogError(exception, "The asset catalog of package {Package} in {Content} is unreadable", package,
                    content.Id);
                return [];
            }
        }
    }
}

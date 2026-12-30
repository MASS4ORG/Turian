namespace Turian.Editor.Core;

public sealed partial class AssetImporter
{
    // The model prefab's JSON as it was before a re-import cleared it, and the ones whose content then changed.
    readonly ConcurrentDictionary<Guid, string> prefabsBeforeImport = new();
    readonly ConcurrentDictionary<Guid, string> changedPrefabs = new();

    /// <summary>
    /// The model prefabs a re-import rewrote with different content, with what each held before, so the thread that
    /// owns the open scenes can refresh their instances. Each prefab is returned once.
    /// </summary>
    /// <returns>The prefab ids and their previous JSON; empty when nothing changed.</returns>
    public IReadOnlyList<(Guid PrefabId, string PreviousJson)> TakeChangedPrefabs()
    {
        List<(Guid, string)> taken = [];
        foreach (var prefabId in changedPrefabs.Keys)
        {
            if (changedPrefabs.TryRemove(prefabId, out var previous))
            {
                taken.Add((prefabId, previous));
            }
        }

        return taken;
    }

    void RememberPrefabBeforeClear(Guid assetId, string importDirectory)
    {
        var prefabId = AssetIdFactory.Derive(assetId, "prefab");
        var path = Path.Combine(importDirectory, childAssetsDirectoryName, $"{prefabId:N}.json");
        if (File.Exists(path))
        {
            prefabsBeforeImport[prefabId] = File.ReadAllText(path);
        }
    }

    void NotePrefabChange(Guid prefabId, string? childPath)
    {
        if (prefabsBeforeImport.TryRemove(prefabId, out var previous) && childPath is not null
            && File.ReadAllText(childPath) != previous)
        {
            changedPrefabs.TryAdd(prefabId, previous);
        }
    }

    static Dictionary<string, string> MapTargetArtifacts(
        IAssetImporter? importer,
        IReadOnlyList<string> artifacts)
    {
        var targets = importer?.BuildTargets ?? [];
        var mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < targets.Count && i < artifacts.Count; i++)
        {
            mapped[targets[i]] = artifacts[i];
        }

        return mapped;
    }

    /// <summary>
    /// Emits the child assets a source file declares — one <see cref="MaterialAsset"/> per material
    /// and one <see cref="TextureAsset"/> per image, for formats that have them — serializing each
    /// into the parent's import directory and registering it in the asset database.
    /// </summary>
    /// <remarks>
    /// Child ids are derived from the parent via <see cref="AssetIdFactory.Derive"/>, so they are
    /// stable across reimports and a scene's references survive a re-export of the source model.
    /// Children that no longer exist in the source — a material the artist deleted — are pruned.
    /// Must run after <see cref="ImportAssetToCache"/>, which clears the import directory.
    /// </remarks>
    /// <summary>
    /// Registers files a source asset references, so a model's textures resolve to the assets of
    /// the texture files themselves rather than to copies owned by the model.
    /// </summary>
    sealed class ImportContext(AssetImporter importer) : IAssetImportContext
    {
        /// <inheritdoc/>
        public Guid EnsureAsset(string absolutePath)
        {
            if (string.IsNullOrWhiteSpace(absolutePath) || !File.Exists(absolutePath))
            {
                return Guid.Empty;
            }

            var fullPath = Path.GetFullPath(absolutePath);
            importer.EnsureAssetImported(fullPath, overwriteExisting: false);

            var metaFilePath = GetMetaFilePath(fullPath);
            return File.Exists(metaFilePath) ? Asset.Load(metaFilePath)?.Id ?? Guid.Empty : Guid.Empty;
        }

        /// <inheritdoc/>
        public void ConfigureTexture(string absolutePath, bool isSrgb, bool flipGreenChannel)
        {
            if (string.IsNullOrWhiteSpace(absolutePath) || !File.Exists(absolutePath))
            {
                return;
            }

            var fullPath = Path.GetFullPath(absolutePath);
            var metaFilePath = GetMetaFilePath(fullPath);
            if (!File.Exists(metaFilePath) || Asset.Load(metaFilePath) is not TextureAsset texture
                || IsConfigured(texture, isSrgb, flipGreenChannel))
            {
                return;
            }

            texture.IsSrgb = isSrgb;
            texture.FlipGreenChannel = flipGreenChannel;
            texture.RelativePath = fullPath;
            WriteTextureMeta(texture, fullPath, metaFilePath);
            importer.ImportAssetToCache(texture, fullPath, out _);
        }

        // True when the texture already has these settings, so there is nothing to change.
        static bool IsConfigured(TextureAsset texture, bool isSrgb, bool flipGreenChannel) =>
            texture.IsSrgb == isSrgb && texture.FlipGreenChannel == flipGreenChannel;

        // A store package's meta is read-only; the import still applies the model's choice.
        void WriteTextureMeta(TextureAsset texture, string fullPath, string metaFilePath)
        {
            if (importer.PackageRootOf(fullPath) is not { ReadOnly: true })
            {
                File.WriteAllText(metaFilePath, importer.SerializeMetaFile(texture, fullPath));
            }
        }
    }

    // Writes a child's payload into the child directory; null, after a warning, when the importer or the disk fails.
    string? WriteChildAsset(
        IAssetImporter importer, Asset asset, Asset child, string sourceFilePath, string childDirectory)
    {
        try
        {
            var binaryContent = importer.CreateChildAssetBinaryContent(asset.Id, child, sourceFilePath);
            if (binaryContent is not null)
            {
                var binaryPath = Path.Combine(childDirectory, $"{child.Id:N}.bin");
                File.WriteAllBytes(binaryPath, binaryContent);
                return binaryPath;
            }

            var childPath = Path.Combine(childDirectory, $"{child.Id:N}.json");
            File.WriteAllText(
                childPath,
                importer.CreateChildAssetContent(asset.Id, child, sourceFilePath) ?? SerializeAssetMetadata(child));
            return childPath;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Failed to write child asset {ChildAssetId} of {Source}",
                child.Id,
                DisplaySource(sourceFilePath, asset.Id));
            return null;
        }
    }

    // The assets asked for their children right now; files that reference each other would import each other forever.
    readonly HashSet<Guid> registeringChildren = [];

    void RegisterChildAssets(Asset asset, string sourceFilePath)
    {
        var importer = assetImporters.FirstOrDefault(candidate => candidate.IsValid(sourceFilePath));
        if (importer is null || !registeringChildren.Add(asset.Id))
        {
            return;
        }

        List<Asset> children;
        try
        {
            children = [.. importer.CreateChildAssets(asset.Id, sourceFilePath, new ImportContext(this))];
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Importer {ImporterId} failed to enumerate child assets for {Source}",
                importer.GetType().Name,
                DisplaySource(sourceFilePath, asset.Id));
            return;
        }
        finally
        {
            registeringChildren.Remove(asset.Id);
        }

        if (children.Count == 0)
        {
            // Nothing to emit, but a previous import may have left children behind.
            assetDatabase.RemoveChildAssets(asset.Id);
            return;
        }

        var childDirectory = Path.Combine(GetAssetImportDirectory(asset.Id), childAssetsDirectoryName);
        Directory.CreateDirectory(childDirectory);

        var registered = new HashSet<Guid>();

        foreach (var child in children)
        {
            if (child.Id == Guid.Empty || !registered.Add(child.Id))
            {
                continue;
            }

            var childPath = WriteChildAsset(importer, asset, child, sourceFilePath, childDirectory);
            if (childPath is null)
            {
                registered.Remove(child.Id);
                continue;
            }

            if (!assetDatabase.RegisterChildAsset(asset.Id, child, childPath))
            {
                registered.Remove(child.Id);
            }
            else if (child is Prefab)
            {
                NotePrefabChange(child.Id, childPath);
            }
        }

        var pruned = assetDatabase.RemoveChildAssets(asset.Id, registered);

        logger.LogDebug(
            "Registered {ChildCount} child assets for {Source}; pruned {PrunedCount} stale",
            registered.Count,
            DisplaySource(sourceFilePath, asset.Id),
            pruned);
    }

}

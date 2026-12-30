namespace Turian.Editor.Core;

public sealed partial class AssetImporter
{
    /// <summary>
    /// Synchronously imports the asset at <paramref name="filePath"/> into the cache,
    /// creating or updating its meta file and asset-database record. Use this when
    /// the editor has just written the file to disk and the play runtime must read
    /// the latest content immediately, bypassing the file-watcher delay.
    /// </summary>
    public void ReimportNow(string filePath, bool overwriteExisting = true)
    {
        lock (syncRoot)
        {
            EnsureAssetImported(filePath, overwriteExisting);
        }
    }

    /// <summary>Writes <paramref name="asset"/>'s metadata beside a source that has none, keeping its id.</summary>
    internal void RestoreMetadata(Asset asset, string sourcePath)
    {
        lock (syncRoot)
        {
            var metaPath = GetMetaFilePath(sourcePath);
            if (!File.Exists(metaPath))
            {
                _ = SaveAssetMetadata(asset, metaPath, overwrite: false);
            }
        }
    }

    internal string? ReadDataAssetSource(Guid id)
    {
        if (assetDatabase.TryGetAsset(id, out var record) && record is not null)
        {
            var path = Path.GetFullPath(record.SourceRelativePath, record.ProjectRootPath);
            if (GenericAssetImporter.IsDataAssetPath(path) && File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }
        return DataAssetVariants.ReadFromDatabase(assetDatabase, id);
    }

    void EnsureAssetImported(string filePath, bool overwriteExisting, bool force = false)
    {
        if (!CanImportSource(filePath))
        {
            return;
        }

        var metaFilePath = GetMetaFilePath(filePath);

        // A store package is shared and read-only: it must ship its metas, and its files never change.
        if (TryRegisterReadOnlyAsset(filePath, metaFilePath))
        {
            return;
        }

        if (!overwriteExisting && File.Exists(metaFilePath))
        {
            if (TryRegisterMetadata(metaFilePath, force))
            {
                return;
            }
        }

        Asset asset;
        bool saved;
        try
        {
            var read = ReadMetaText(metaFilePath);
            if (read is "" && DateTime.UtcNow - File.GetLastWriteTimeUtc(metaFilePath) < BeingWritten)
            {
                return;
            }

            asset = CreateOrLoadAssetMetadata(filePath, metaFilePath);
            saved = TrySaveUnchangedMetadata(asset, metaFilePath, read);
        }
        catch (Exception ex) when (IsUnavailableType(ex))
        {
            WarnUnavailableType(metaFilePath, ex);
            return;
        }
        catch (Exception ex) when (File.Exists(metaFilePath) && ex is not (OperationCanceledException or OutOfMemoryException))
        {
            WarnKeptMetadata(metaFilePath, ex);
            return;
        }

        if (!saved)
        {
            // Whatever made the asset, such as Build Profiles or a git checkout, wrote its meta meanwhile, and
            // references use the id in that one.
            EnsureAssetImported(filePath, overwriteExisting, force);
            return;
        }

        if (!TryImportAssetToCache(asset, filePath, out _, out _, force))
        {
            return;
        }

        logger.LogDebug(
            "Asset metadata {Action}: {MetaFilePath}",
            overwriteExisting ? "updated" : "created",
            DisplayPath(metaFilePath));

        var batched = pendingBatch is not null;
        FinishAssetImport(asset, filePath, notify: true);
        if (!batched)
        {
            assetDatabase.NotifyAssetReimported(asset.Id);
        }
    }

    bool TryRegisterMetadata(string path, bool force = false)
    {
        try { return RegisterExistingMetaFile(path, force); }
        catch (Exception ex) when (IsUnavailableType(ex))
        {
            WarnUnavailableType(path, ex);
            return true;
        }
        catch (JsonException ex) when (IsUnparseable(ex))
        {
            logger.LogWarning(
                ex,
                "Failed to register asset meta file {MetaFilePath}. Overwriting malformed metadata",
                DisplayPath(path));
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            WarnKeptMetadata(path, ex);
            return true;
        }
    }

    /// <summary>
    /// Text that is not a valid meta. The parser wraps syntax errors in a <see cref="JsonException"/>, but it also wraps a
    /// failure inside an asset's own setter, and only the first kind leaves the inner exception as JSON.
    /// </summary>
    static bool IsUnparseable(JsonException exception) =>
        !IsUnavailableType(exception) && (exception.InnerException is null or JsonException);

    void WarnKeptMetadata(string metaFilePath, Exception ex) => logger.LogWarning(
        ex,
        "Asset meta file {MetaFilePath} could not be loaded, so it is kept and its asset is skipped. "
        + "Fix the error, then reimport",
        DisplayPath(metaFilePath));

    // Writing a file empties it first. One left empty for longer is broken and is replaced; a meta that is filled later
    // is imported by the watcher then.
    static readonly TimeSpan BeingWritten = TimeSpan.FromSeconds(5);

    static string? ReadMetaText(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>
    /// Writes a meta that still holds the text it was made from. False when something else wrote it since: that one has
    /// the id references use, and this one would replace it with an older id.
    /// </summary>
    /// <param name="asset">The metadata to write.</param>
    /// <param name="path">The meta file.</param>
    /// <param name="read">What the file held before <paramref name="asset"/> was made, or null when it was missing.</param>
    bool TrySaveUnchangedMetadata(Asset asset, string path, string? read)
    {
        if (ReadMetaText(path) != read)
        {
            return false;
        }

        return SerializeMetaFile(asset, GetAssetPathFromMeta(path)) == read
               || SaveAssetMetadata(asset, path, overwrite: read is not null);
    }

    /// <summary>Writes a meta; without <paramref name="overwrite"/>, one that exists stays and the result is false.</summary>
    bool SaveAssetMetadata(Asset asset, string path, bool overwrite = true)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Written aside and moved in, because the watcher and the scan can read a meta while it is being saved.
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporary, SerializeMetaFile(asset, GetAssetPathFromMeta(path)));
        try
        {
            if (overwrite || OperatingSystem.IsWindows())
            {
                File.Move(temporary, path, overwrite);
            }
            else
            {
                // Off Windows, a move checks for the file and then replaces it, so it can lose one written in between.
                File.CreateHardLink(path, temporary);
                File.Delete(temporary);
            }

            return true;
        }
        catch (IOException) when (!overwrite && File.Exists(path))
        {
            File.Delete(temporary);
            return false;
        }
        catch (Exception ex) when (!overwrite && ex is IOException or UnauthorizedAccessException
                                      && File.Exists(temporary))
        {
            // A drive without hard links, such as FAT.
            File.Move(temporary, path, overwrite: false);
            return true;
        }
    }

    bool CanImportSource(string path) =>
        !ShouldIgnorePath(path) && !IsMetaFilePath(path) && File.Exists(path);

    bool TryRegisterReadOnlyAsset(string path, string metaPath)
    {
        if (PackageRootOf(path) is not { ReadOnly: true })
        {
            return false;
        }

        if (File.Exists(metaPath))
        {
            try
            {
                _ = RegisterExistingMetaFile(metaPath);
            }
            catch (Exception ex) when (IsUnavailableType(ex))
            {
                WarnUnavailableType(metaPath, ex);
            }
        }
        else
        {
            logger.LogWarning(
                "Package asset {FilePath} has no meta file and cannot be given one; it is skipped",
                DisplayPath(path));
        }

        return true;
    }

    /// <summary>
    /// The type comes from a brick or assembly that is not installed or not loaded yet; rewriting the meta would lose
    /// its id, so the asset is left as it is and imported again once a compile may have registered the type.
    /// </summary>
    void WarnUnavailableType(string metaFilePath, Exception ex)
    {
        var assetPath = GetAssetPathFromMeta(metaFilePath);
        lock (batchLock)
        {
            _ = deferredImports.Add(assetPath);
            if (userTypesPending)
            {
                logger.LogDebug("{Asset} waits for the user code that defines its type", DisplayPath(assetPath));
                return;
            }

            var typeId = ex is UnresolvableTypeIdException unresolved ? unresolved
                : ex.InnerException is not null ? FindUnresolvable(ex) : null;
            var type = typeId is not null ? $"type {typeId.TypeId}" : BrokenAssemblies.MissingAssembly(ex) ?? "its type";
            // Every asset of one missing type fails the same way; one warning names it and the rest are counted as skipped.
            if (!warnedUnavailableTypes.Add(type))
            {
                return;
            }

            logger.LogWarning(
                "{Asset} is skipped because {Type} is not loaded. Other assets of that type are skipped too. " +
                "Compile the user code or install the brick that defines it, then reimport.",
                DisplayPath(assetPath),
                type);
        }
    }

    static UnresolvableTypeIdException? FindUnresolvable(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is UnresolvableTypeIdException found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Completes an import: rebuilds the database, registers the asset's children and persists the
    /// catalog. Inside a folder scan the work is deferred so the whole scan pays for it once.
    /// </summary>
    void FinishAssetImport(Asset asset, string sourceFilePath, bool notify)
    {
        if (pendingBatch is not null)
        {
            lock (batchLock)
            {
                pendingBatch.Add((asset, sourceFilePath));
            }

            return;
        }

        RebuildDatabase();
        var started = ImportTiming.Begin();
        RegisterChildAssets(asset, sourceFilePath);
        ImportTiming.End("import.child_assets", started);
        RefreshPrefabComponentIndex(asset, ResolveImportedPrimaryPath(asset.Id));
        SaveIndexStamp(asset.Id);
        PersistCacheCatalog();

        if (notify)
        {
            NotifyAssetsChanged();
        }
    }

    bool RegisterExistingMetaFile(string metaFilePath, bool force = false)
    {
        if (!File.Exists(metaFilePath))
        {
            return false;
        }

        var asset = Asset.Load(metaFilePath);
        if (asset is null)
        {
            logger.LogWarning("Could not deserialize asset meta file {MetaFilePath}", DisplayPath(metaFilePath));
            return false;
        }

        var assetPath = GetAssetPathFromMeta(metaFilePath);
        var storedPath = asset.RelativePath;
        asset = ApplyImportOverrides(asset, assetPath);
        asset.RelativePath = assetPath;

        if (!File.Exists(assetPath))
        {
            CleanupImportedArtifactsForAsset(asset);
            RebuildDatabase();
            return false;
        }

        // shortcut: a read-only package's meta stays as shipped, because the database reads types from the meta; type the
        // record itself if such packages ship untyped metas.
        if (PackageRootOf(assetPath) is not { ReadOnly: true })
        {
            // A meta written before the file had its importer is typed now.
            var typed = UpgradeUntypedMetadata(asset, assetPath);
            if (!ReferenceEquals(typed, asset) || IsMachineSpecificPath(storedPath))
            {
                asset = typed;
                _ = SaveAssetMetadata(asset, metaFilePath);
            }
        }

        if (!TryImportAssetToCache(asset, assetPath, out var imported, out var indexValid, force))
        {
            return true;
        }

        if (imported || !indexValid)
        {
            FinishAssetImport(asset, assetPath, notify: false);
        }

        return true;
    }

    Asset ApplyImportOverrides(Asset asset, string path)
    {
        if (PackageRootOf(path) is null || importOverrides.Get(asset.Id) is null)
        {
            return asset;
        }

        return Serializer.LoadData<Asset>(importOverrides.Apply(asset.Id, SerializeAssetMetadata(asset))) ?? asset;
    }

    void NotifyAssetsChanged()
    {
        AssetsChanged?.Invoke();
    }

    /// <summary>
    /// What an asset's import settings hash covers: its metadata without where the file is, so a moved project or a
    /// brick installed elsewhere, including a bake twin, keeps its imports.
    /// </summary>
    internal static string ImportSettingsOf(Asset asset)
    {
        var node = JsonNode.Parse(SerializeAssetMetadata(asset));
        _ = (node as JsonObject)?.Remove(nameof(Asset.RelativePath));
        return node?.ToJsonString() ?? string.Empty;
    }

    /// <summary>Serializes asset metadata with its concrete importer settings and type identity.</summary>
    /// <param name="asset">The metadata to write beside an asset.</param>
    /// <returns>The serialized metadata.</returns>
    public static string SerializeAssetMetadata(Asset asset)
    {
        return asset switch
        {
            Prefab prefab => Serializer.Serialize(prefab),
            DataAssetAsset dataAssetAsset => Serializer.Serialize(dataAssetAsset),
            ModelImportAsset modelImportAsset => Serializer.Serialize(modelImportAsset),
            ModelAssetMeta modelAssetMeta => Serializer.Serialize(modelAssetMeta),
            TextureAssetMeta textureAssetMeta => Serializer.Serialize(textureAssetMeta),
            SoundAssetMeta soundAssetMeta => Serializer.Serialize(soundAssetMeta),
            _ => Serializer.Serialize(asset)
        };
    }

    Asset CreateOrLoadAssetMetadata(string filePath, string metaFilePath)
    {
        if (File.Exists(metaFilePath))
        {
            try
            {
                var existing = Asset.Load(metaFilePath);
                if (existing is not null)
                {
                    existing = UpgradeUntypedMetadata(existing, filePath);
                    existing.RelativePath = filePath;
                    ApplyTypedDefaults(existing, filePath);
                    return existing;
                }
            }
            catch (JsonException ex) when (IsUnparseable(ex))
            {
                // Only a meta that cannot be parsed reaches here; it is replaced.
            }
        }

        var asset = CreateAssetMetadata(filePath);
        asset.RelativePath = filePath;
        ApplyTypedDefaults(asset, filePath);
        return asset;
    }

    /// <summary>
    /// A meta written as a bare <see cref="Asset"/> — before its importer produced a typed one, or by a
    /// copy the fallback importer picked up — is recreated as the type its importer now makes, keeping
    /// its id so every reference to it still resolves.
    /// </summary>
    Asset UpgradeUntypedMetadata(Asset existing, string filePath)
    {
        if (existing.GetType() != typeof(Asset))
        {
            return existing;
        }

        var typed = CreateAssetMetadata(filePath);
        if (typed.GetType() == typeof(Asset))
        {
            return existing;
        }

        typed.Id = existing.Id;
        return typed;
    }

    Asset CreateAssetMetadata(string filePath)
    {
        foreach (var importer in assetImporters)
        {
            if (!importer.IsValid(filePath))
            {
                continue;
            }

            var asset = importer.CreateAsset(filePath);
            asset.RelativePath = filePath;
            ApplyTypedDefaults(asset, filePath);
            return asset;
        }

        var fallback = CreateDefaultAsset(filePath);
        ApplyTypedDefaults(fallback, filePath);
        return fallback;
    }

    bool TryImportAssetToCache(
        Asset asset, string sourceFilePath, out bool imported, out bool indexValid, bool force = false)
    {
        try
        {
            imported = ImportAssetToCache(asset, sourceFilePath, out indexValid, force);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Unreadable source data is the file's fault: the reason says it all, and a stack trace only hides it.
            logger.LogError(ex is InvalidDataException ? null : ex, "Failed to import asset {Source}: {Reason}",
                DisplaySource(sourceFilePath, asset.Id), ex.Message);
            imported = false;
            indexValid = false;
            return false;
        }
    }

    bool ImportAssetToCache(Asset asset, string sourceFilePath, out bool indexValid, bool force = false)
    {
        indexValid = false;
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);

        if (cacheAssetsRootPath is null)
        {
            throw new InvalidOperationException("Asset cache paths were not initialized.");
        }

        var importDirectory = GetAssetImportDirectory(asset.Id);
        Directory.CreateDirectory(importDirectory);

        var settingsHash = ComputeStringHash(ImportSettingsOf(asset));
        var manifestPath = Path.Combine(importDirectory, importManifestFileName);

        var importer = assetImporters.FirstOrDefault(candidate => candidate.IsValid(sourceFilePath));
        var importerVersion = importer?.Version ?? 1;

        var existingManifest = LoadManifest(manifestPath);
        var source = new FileInfo(sourceFilePath);
        var sourceHash = SourceHash(existingManifest, source);
        if (ReusableManifest(asset, sourceFilePath, existingManifest, (sourceHash, settingsHash, importerVersion), force)
            is { } reusable)
        {
            UpdateSourceStamp(reusable, source, manifestPath);
            indexValid = HasCachedIndex(reusable);
            return false;
        }

        RememberPrefabBeforeClear(asset.Id, importDirectory);
        ClearImportDirectory(importDirectory);
        Directory.CreateDirectory(importDirectory);

        var started = ImportTiming.Begin();
        var artifacts = importer is null
            ? IAssetImporter.CopySourceToCache(sourceFilePath, importDirectory)
            : importer.ImportToCache(asset, sourceFilePath, importDirectory);
        ImportTiming.End("import.to_cache", started);

        if (artifacts.Count == 0)
        {
            throw new InvalidOperationException(
                $"Importer produced no cache artifact for '{sourceFilePath}'.");
        }

        var primaryArtifactOutputFileName = artifacts[0];
        var primaryArtifactPath = Path.Combine(importDirectory, primaryArtifactOutputFileName);

        var manifest = new ImportedAssetManifest
        {
            AssetId = asset.Id,
            SourceRelativePath = ToProjectRelativePath(sourceFilePath),
            MetaRelativePath = ToProjectRelativePath(GetMetaFilePath(sourceFilePath)),
            AssetTypeName = asset.GetType().FullName ?? nameof(Asset),
            ImporterId = ResolveImporterId(sourceFilePath),
            PipelineVersion = pipelineVersion,
            ImporterVersion = importerVersion,
            SourceHash = sourceHash,
            SourceLength = source.Length,
            SourceLastWriteTimeUtc = source.LastWriteTimeUtc,
            SettingsHash = settingsHash,
            PrimaryArtifactFileName = primaryArtifactOutputFileName,
            Artifacts = [.. artifacts],
            TargetArtifacts = MapTargetArtifacts(importer, artifacts),
            ImportedAtUtc = DateTimeOffset.UtcNow
        };

        Serializer.Save(manifestPath, manifest);
        return true;
    }

}

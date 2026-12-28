namespace Turian.Editor.Core;

/// <summary>Builds a patch from two single-package release inventories.</summary>
[PublicAPI]
public static class BuildPatchGenerator
{
    /// <summary>Writes changed payloads after validating both packages and their effective dependency graph.</summary>
    /// <param name="baseline">The baseline release manifest.</param>
    /// <param name="baselineRoot">The baseline package root.</param>
    /// <param name="current">The current release manifest.</param>
    /// <param name="currentRoot">The current package root.</param>
    /// <param name="outputPath">A new output file, outside both package roots.</param>
    /// <param name="catalogOutputPath">A new runtime catalog path, required when adding assets.</param>
    /// <returns>The number of patch entries.</returns>
    public static int Generate(BuildManifest baseline, string baselineRoot, BuildManifest current, string currentRoot,
        string outputPath, string? catalogOutputPath = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        if (!string.Equals(baseline.ProfileId, current.ProfileId, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Patch releases must use the same build profile.");
        }
        var basePath = PackagePath(baseline, baselineRoot);
        var currentPath = PackagePath(current, currentRoot);
        var output = Path.GetFullPath(outputPath);
        if (IsWithin(baselineRoot, output) || IsWithin(currentRoot, output))
        {
            throw new InvalidOperationException("The patch output must be outside both release roots.");
        }

        using var baseReader = OapReader.OpenFile(basePath);
        using var currentReader = OapReader.OpenFile(currentPath);
        var baseAssets = ReadRelease(baseline, baseReader);
        var currentAssets = ReadRelease(current, currentReader);
        if (baseAssets.Keys.Except(currentAssets.Keys).Any())
        {
            throw new NotSupportedException("Patch generation does not support asset deletions.");
        }

        var changed = currentAssets.Values.Where(asset => !baseAssets.TryGetValue(asset.Record.Id, out var previous) ||
            !string.Equals(previous.Record.ContentDigest, asset.Record.ContentDigest, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static asset => asset.Record.Id).ToArray();
        var changedIds = changed.Select(static asset => asset.Record.Id).ToHashSet();
        if (catalogOutputPath is null && currentAssets.Keys.Except(baseAssets.Keys).Any())
        {
            throw new InvalidOperationException("New assets require a generated runtime catalog.");
        }
        foreach (var asset in currentAssets.Values)
        {
            if (!changedIds.Contains(asset.Record.Id) &&
                (!asset.Dependencies.Order().SequenceEqual(baseAssets[asset.Record.Id].Dependencies.Order()) ||
                 !asset.Record.DirectDependencies.Order().SequenceEqual(
                     baseAssets[asset.Record.Id].Record.DirectDependencies.Order())))
            {
                throw new NotSupportedException("A dependency-only change cannot be represented by a payload patch.");
            }
        }

        var effective = baseAssets.ToDictionary(static pair => pair.Key, static pair => pair.Value);
        foreach (var asset in changed)
        {
            effective[asset.Record.Id] = asset;
        }
        foreach (var asset in effective.Values)
        {
            foreach (var dependency in asset.Dependencies.Concat(asset.Record.DirectDependencies).Distinct())
            {
                if (!effective.ContainsKey(dependency))
                {
                    throw new InvalidDataException($"Asset {asset.Record.Id} has unresolved dependency {dependency}.");
                }
            }
        }

        var baseName = OapManifest.TryParse(baseReader.Manifest)?.Name;
        if (string.IsNullOrWhiteSpace(baseName))
        {
            throw new InvalidDataException("The baseline package must have a valid name.");
        }
        var writer = new OapWriter();
        foreach (var asset in changed)
        {
            writer.Add(asset.Record.Id, currentReader.ReadAsset(asset.Entry), assetType: asset.Entry.AssetType,
                compression: OapCompressChoice.Fixed(OapCompression.Store), dependencies: asset.Dependencies);
        }
        writer.SetManifest(JsonSerializer.Serialize(new { name = baseName + "-patch", requires = new[] { baseName } }));
        var catalogOutput = catalogOutputPath is null ? null : Path.GetFullPath(catalogOutputPath);
        string? catalogJson = null;
        if (catalogOutput is not null)
        {
            if (IsWithin(baselineRoot, catalogOutput) || IsWithin(currentRoot, catalogOutput) || catalogOutput == output)
            {
                throw new InvalidOperationException("The catalog output must be outside both release roots and the patch.");
            }
            catalogJson = MakeCatalog(basePath, currentPath, baseAssets, currentAssets);
        }
        var createdCatalog = false;
        var createdPatch = false;
        try
        {
            if (catalogOutput is not null)
            {
                using var catalogStream = new FileStream(catalogOutput, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                createdCatalog = true;
                using var text = new StreamWriter(catalogStream);
                text.Write(catalogJson);
            }
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            createdPatch = true;
            writer.WriteTo(stream);
        }
        catch
        {
            if (createdPatch)
            {
                File.Delete(output);
            }
            if (createdCatalog)
            {
                File.Delete(catalogOutput!);
            }
            throw;
        }
        return changed.Length;
    }

    static string MakeCatalog(string basePath, string currentPath, IReadOnlyDictionary<Guid, PatchAsset> baseline,
        IReadOnlyDictionary<Guid, PatchAsset> current)
    {
        var oldCatalog = LoadCatalog(basePath, baseline.Keys);
        var newCatalog = LoadCatalog(currentPath, current.Keys);
        var baseRoute = oldCatalog.Records.Select(static record => record.ImportedRelativePath).Distinct().Single();
        var oldRecords = oldCatalog.Records.ToDictionary(static record => record.AssetId);
        foreach (var record in newCatalog.Records)
        {
            if (oldRecords.TryGetValue(record.AssetId, out var previous) &&
                (record.AssetTypeName != previous.AssetTypeName || record.DataAssetPayloadTypeId != previous.DataAssetPayloadTypeId))
            {
                throw new InvalidDataException($"Runtime type changed for asset {record.AssetId}.");
            }
            record.ImportedRelativePath = baseRoute;
            record.Artifacts = [baseRoute];
        }
        return Serializer.Serialize(newCatalog);
    }

    static AssetCatalog LoadCatalog(string packagePath, IEnumerable<Guid> ids)
    {
        var path = Path.Combine(Path.GetDirectoryName(packagePath)!, "assetCatalog.json");
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidDataException("Runtime catalog cannot be a symbolic link.");
        }
        var catalog = Serializer.Load<AssetCatalog>(path) ?? throw new InvalidDataException("Runtime catalog is missing.");
        if (catalog.Version != AssetCatalog.CurrentVersion || catalog.Records is null ||
            catalog.Records.Select(static record => record.AssetId).Distinct().Count() != catalog.Records.Count ||
            !catalog.Records.Select(static record => record.AssetId).Order().SequenceEqual(ids.Order()) ||
            catalog.Records.Any(record => record.StorageKind != AssetStorageKind.Oap ||
                string.IsNullOrWhiteSpace(record.AssetTypeName) ||
                (record.AssetTypeName == typeof(DataAssetAsset).FullName && record.DataAssetPayloadTypeId == Guid.Empty) ||
                record.PrimaryContentKey != AssetRecord.CreatePrimaryContentKey(record.AssetId) ||
                Path.IsPathRooted(record.ImportedRelativePath) ||
                record.ImportedRelativePath.Replace('\\', '/').Split('/').Any(static part => part is "" or "." or "..") ||
                Path.GetFileName(record.ImportedRelativePath) != Path.GetFileName(packagePath)))
        {
            throw new InvalidDataException("Runtime catalog does not match the selected package.");
        }
        return catalog;
    }

    static string PackagePath(BuildManifest manifest, string root)
    {
        if (manifest.FormatVersion != BuildManifest.CurrentFormatVersion || manifest.Packages.Count != 1 ||
            manifest.Packages[0].Role != BuildPackageRole.Base)
        {
            throw new NotSupportedException("Patch generation requires exactly one base package per release.");
        }
        var name = manifest.Packages[0].FileName;
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name))
        {
            throw new InvalidDataException("A package path must be relative to its release root.");
        }
        var path = Path.GetFullPath(Path.Combine(root, name));
        if (!IsWithin(root, path))
        {
            throw new InvalidDataException("A package path escapes its release root.");
        }
        var relative = Path.GetRelativePath(Path.GetFullPath(root), path);
        var part = Path.GetFullPath(root);
        foreach (var component in relative.Split(Path.DirectorySeparatorChar))
        {
            part = Path.Combine(part, component);
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("Package paths cannot traverse symbolic links.");
            }
        }
        return path;
    }

    static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !Path.IsPathRooted(relative);
    }

    static Dictionary<Guid, PatchAsset> ReadRelease(BuildManifest manifest, OapReader reader)
    {
        var package = manifest.Packages[0];
        var records = manifest.Assets.Where(static asset => asset.Packages.Count > 0).ToArray();
        if (records.Any(asset => asset.Id == Guid.Empty || asset.Packages.Count != 1 ||
                asset.Packages[0] != package.PackageId) || records.Length != reader.Entries.Count ||
            records.Select(static asset => asset.Id).Distinct().Count() != records.Length)
        {
            throw new InvalidDataException("Package entries and manifest ownership do not match.");
        }
        var result = new Dictionary<Guid, PatchAsset>();
        foreach (var record in records)
        {
            var entry = reader.FindById(record.Id) ?? throw new InvalidDataException($"Missing asset {record.Id}.");
            if (entry.IsTombstone || entry.Encryption != OapEncryption.None)
            {
                throw new NotSupportedException("Encrypted entries and tombstones are not supported by patch generation.");
            }
            var bytes = reader.ReadAsset(entry);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var dependencies = reader.Dependencies(entry);
            if (!string.Equals(digest, record.ContentDigest, StringComparison.OrdinalIgnoreCase) ||
                !dependencies.Order().SequenceEqual(record.OapDependencies.Order()))
            {
                throw new InvalidDataException($"Package content does not match manifest for {record.Id}.");
            }
            result.Add(record.Id, new PatchAsset(record, entry, dependencies));
        }
        return result;
    }

    sealed record PatchAsset(BuildManifestAsset Record, OapIndexEntry Entry, Guid[] Dependencies);
}

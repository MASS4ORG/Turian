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
    /// <returns>The number of patch entries.</returns>
    public static int Generate(BuildManifest baseline, string baselineRoot, BuildManifest current, string currentRoot,
        string outputPath)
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
        SetKey(baseReader, baseline);
        SetKey(currentReader, current);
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
        var encryption = OapEncryption.None;
        if (current.ContentKey is { } passphrase)
        {
            writer.SetKey(OapCrypto.DeriveKey(passphrase));
            encryption = OapEncryption.ChaCha20;
        }
        foreach (var asset in changed)
        {
            writer.Add(asset.Record.Id, currentReader.ReadAsset(asset.Entry), assetType: asset.Entry.AssetType,
                compression: OapCompressChoice.Fixed(OapCompression.Store), encryption: encryption,
                dependencies: asset.Dependencies);
        }
        writer.Add(RuntimeCatalog.EntryId, PatchCatalog(baseReader, baseAssets.Keys, currentReader, currentAssets.Keys,
            changedIds).ToBytes(), encryption: encryption);
        writer.SetManifest(JsonSerializer.Serialize(new { name = baseName + "-patch", requires = new[] { baseName } }));
        var created = false;
        try
        {
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            writer.WriteTo(stream);
        }
        catch
        {
            if (created)
            {
                File.Delete(output);
            }
            throw;
        }
        return changed.Length;
    }

    static void SetKey(OapReader reader, BuildManifest manifest)
    {
        if (manifest.ContentKey is { } passphrase)
        {
            reader.SetKey(OapCrypto.DeriveKey(passphrase));
        }
    }

    // Describes what the patch carries, and assets only moved or relabeled: the game reads the rest from the base
    // package's own catalog.
    static RuntimeCatalog PatchCatalog(OapReader baseReader, IEnumerable<Guid> baseIds, OapReader currentReader,
        IEnumerable<Guid> currentIds, HashSet<Guid> changed)
    {
        var previous = ReadCatalog(baseReader, baseIds).Assets.ToDictionary(static asset => asset.Id);
        var catalog = ReadCatalog(currentReader, currentIds);
        foreach (var asset in catalog.Assets)
        {
            if (previous.TryGetValue(asset.Id, out var old) && (asset.Type != old.Type || asset.PayloadType != old.PayloadType))
            {
                throw new InvalidDataException($"Runtime type changed for asset {asset.Id}.");
            }
        }

        return new RuntimeCatalog
        {
            Assets =
            [
                .. catalog.Assets.Where(asset => changed.Contains(asset.Id)
                    || asset.Path != previous[asset.Id].Path
                    || !(asset.Labels ?? []).SequenceEqual(previous[asset.Id].Labels ?? [])),
            ],
        };
    }

    static RuntimeCatalog ReadCatalog(OapReader reader, IEnumerable<Guid> ids)
    {
        var catalog = RuntimeCatalog.Read(reader)
            ?? throw new InvalidDataException("The package has no runtime catalog; export the release again.");
        if (!catalog.Assets.Select(static asset => asset.Id).Order().SequenceEqual(ids.Order()) ||
            catalog.Assets.Any(static asset => string.IsNullOrWhiteSpace(asset.Type) ||
                (asset.Type == typeof(DataAssetAsset).FullName && asset.PayloadType == Guid.Empty)))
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
                asset.Packages[0] != package.PackageId) || records.Length != reader.Entries.Count(static entry => entry.AssetId != RuntimeCatalog.EntryId) ||
            records.Select(static asset => asset.Id).Distinct().Count() != records.Length)
        {
            throw new InvalidDataException("Package entries and manifest ownership do not match.");
        }
        var result = new Dictionary<Guid, PatchAsset>();
        foreach (var record in records)
        {
            var entry = reader.FindById(record.Id) ?? throw new InvalidDataException($"Missing asset {record.Id}.");
            if (entry.IsTombstone || entry.Encryption != OapEncryption.None && manifest.ContentKey is null)
            {
                throw new NotSupportedException("Tombstones, and encrypted entries without the manifest's key, are not supported by patch generation.");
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

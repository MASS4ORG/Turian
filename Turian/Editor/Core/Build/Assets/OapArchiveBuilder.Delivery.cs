using DeliveryManifest = Turian.Editor.Core.BuildManifest;

namespace Turian.Editor.Core;

public sealed partial class OapArchiveBuilder
{
    static void RemovePreviousDelivery(string manifestPath, string contentDirectory)
    {
        if (manifestPath.Length == 0 || !File.Exists(manifestPath))
        {
            return;
        }

        var previous = DeliveryManifest.Load(manifestPath);
        if (!previous.Packages.Any(static p => p.Requires is not null))
        {
            return;
        }

        var owned = new List<string>();
        foreach (var package in previous.Packages)
        {
            var path = Path.GetFullPath(package.FileName, Path.GetDirectoryName(manifestPath)!);
            if (Path.GetDirectoryName(path) == contentDirectory && Path.GetFileName(path) == package.PackageId + OapFormat.FileExtension &&
                File.Exists(path) && new FileInfo(path).Length == package.TotalPackagedBytes)
            {
                owned.Add(path);
            }
            else if (File.Exists(path))
            {
                throw new InvalidOperationException("Previous package does not match the recorded delivery output.");
            }
        }
        foreach (var path in owned)
        {
            File.Delete(path);
        }

        File.Delete(manifestPath);
    }

    /// <summary>Describes the imported assets and their project references, as delivery planning reads them.</summary>
    /// <param name="projectRootPath">The project root.</param>
    /// <param name="options">The target and startup roots used by the build.</param>
    /// <returns>A manifest whose packable assets are in one candidate package.</returns>
    public DeliveryManifest Inventory(string projectRootPath, OapPackOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var root = Path.GetFullPath(projectRootPath);
        var records = LoadSourceCatalog(root).Records;
        return CreateInventory(root, records, Candidates(root, records, options), options);
    }

    static List<AssetRecord> Candidates(string root, IEnumerable<AssetRecord> records, OapPackOptions options) =>
        [.. LoadOrder(records).Where(r => r.AssetId != Guid.Empty && !BuildManifestEmitter.IsBuildOnlyRecord(r) &&
            File.Exists(ResolvePayloadPath(r, root, options.Target))).GroupBy(static r => r.AssetId)
            .Select(static g => g.First())];

    static DeliveryManifest CreateInventory(string root, IEnumerable<AssetRecord> records, List<AssetRecord> candidates,
        OapPackOptions options)
    {
        var manifest = BuildManifestEmitter.Inventory(root, candidates.Concat(records), options);
        var packable = candidates.ToDictionary(static r => r.AssetId);
        foreach (var asset in manifest.Assets)
        {
            if (packable.TryGetValue(asset.Id, out var record))
            {
                asset.Packages.Add("candidate");
                asset.RawBytes = new FileInfo(ResolvePayloadPath(record, root, options.Target)).Length;
            }
        }
        return manifest;
    }

    OapArchiveBuildResult BuildDeliveryPackages(string root, string outputRoot, string contentDirectory,
        string defaultId, string manifestPath, OapPackOptions options)
    {
        var oldPaths = new List<string>();
        if (manifestPath.Length != 0 && File.Exists(manifestPath))
        {
            var previous = DeliveryManifest.Load(manifestPath);
            foreach (var package in previous.Packages)
            {
                var path = Path.GetFullPath(package.FileName, Path.GetDirectoryName(manifestPath)!);
                if (Path.GetDirectoryName(path) == contentDirectory && Path.GetFileName(path) == package.PackageId + OapFormat.FileExtension &&
                    File.Exists(path) && new FileInfo(path).Length == package.TotalPackagedBytes)
                {
                    oldPaths.Add(path);
                }
            }
        }
        var catalogPath = Path.Combine(contentDirectory, runtimeCatalogFileName);
        var sourceRecords = LoadSourceCatalog(root).Records;
        var candidates = Candidates(root, sourceRecords, options);
        var manifest = CreateInventory(root, sourceRecords, candidates, options);
        var delivery = options.Delivery!;
        var plan = BuildPackagePlanner.Plan(manifest, delivery, defaultId, options.Platform);
        if (plan.Packages.Any(static p => p.Role != BuildPackageRole.Base))
        {
            throw new NotSupportedException("Export supports base packages only; optional and overlay packages require runtime mount policy.");
        }
        if (Directory.EnumerateFiles(contentDirectory, "*.oap").Except(oldPaths, StringComparer.Ordinal).Any())
        {
            throw new InvalidOperationException("Content contains an unowned OAP package that would be mounted automatically.");
        }
        var records = candidates.ToDictionary(static r => r.AssetId);
        var assets = manifest.Assets.ToDictionary(static a => a.Id);
        var children = ChildrenByParent(candidates);
        var catalogRecords = new Dictionary<Guid, (AssetRecord Record, string Path)>();
        var written = new List<string>();
        var staging = Path.Combine(outputRoot, ".turian-delivery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var backup = Path.Combine(staging, "backup");
        Directory.CreateDirectory(backup);
        var promoting = false;
        foreach (var asset in manifest.Assets)
        {
            asset.Packages.Clear();
        }

        try
        {
            foreach (var package in plan.Packages)
            {
                var path = Path.Combine(contentDirectory, package.PackageId + OapFormat.FileExtension);
                var (writer, encryption) = CreateWriter(options);
                var digests = new Dictionary<Guid, string>();
                var selected = package.AssetIds.ToHashSet();
                foreach (var record in LoadOrder(package.AssetIds.Select(id => records[id])))
                {
                    var deps = children.GetValueOrDefault(record.AssetId, []).Where(selected.Contains).ToArray();
                    if (!TryAdd(writer, record, root, options, encryption, deps, digests))
                    {
                        throw new IOException($"Imported payload for {record.AssetId} is no longer available.");
                    }
                }
                writer.SetManifest(BuildManifest(package.PackageId, options, package.Requires));
                var stagedPath = Path.Combine(staging, Path.GetFileName(path));
                writer.WriteToFile(stagedPath);
                using var reader = OapReader.OpenFile(stagedPath);
                var definition = delivery.Packages.FirstOrDefault(p => p.Id == package.PackageId);
                manifest.Packages.Add(new BuildManifestPackage
                {
                    PackageId = package.PackageId,
                    Role = package.Role,
                    Requires = [.. package.Requires],
                    Overrides = definition is null ? [] : [.. definition.Overrides.Order()],
                    FileName = manifestPath.Length == 0 ? Path.GetFileName(path) :
                        Path.GetRelativePath(Path.GetDirectoryName(manifestPath)!, path).Replace('\\', '/'),
                    TotalPackagedBytes = new FileInfo(stagedPath).Length,
                    AssetCount = reader.Count,
                });
                foreach (var id in package.AssetIds)
                {
                    var entry = reader.FindById(id) ?? throw new InvalidDataException($"Package entry {id} is missing.");
                    var asset = assets[id];
                    if (asset.Packages.Count == 0)
                    {
                        asset.RawBytes = checked((long)entry.UncompressedSize);
                        asset.PackagedBytes = checked((long)entry.StoredSize);
                        asset.CompressionMethod = entry.Compression.ToString().ToLowerInvariant() + (entry.IsChunked ? "+chunked" : "");
                        asset.Encrypted = entry.Encryption != OapEncryption.None;
                        asset.Crc32 = entry.ContentCrc32;
                        asset.ContentDigest = digests[id];
                        asset.OapDependencies = [.. reader.Dependencies(entry).Distinct().Order()];
                    }
                    asset.Packages.Add(package.PackageId);
                    (asset.PackageMetrics ??= [])[package.PackageId] = checked((long)entry.StoredSize);
                    (asset.PackageAttribution ??= [])[package.PackageId] = plan.Attribution[package.PackageId][id];
                    var reason = plan.Attribution[package.PackageId][id];
                    if (asset.Reason == BuildIncludeReason.Untracked && reason is "explicit root" or "always include")
                    {
                        asset.Reason = BuildIncludeReason.ShippedRoot;
                        asset.WitnessPath = [id];
                    }
                    else if (asset.Reason == BuildIncludeReason.Untracked && reason is "folder" or "label")
                    {
                        asset.Reason = BuildIncludeReason.PackageContents;
                        asset.WitnessPath = [id];
                    }
                    catalogRecords.TryAdd(id, (records[id], Path.Combine(contentDirectoryName, Path.GetFileName(path))));
                }
            }
            var queue = new Queue<BuildManifestAsset>(manifest.Assets.Where(static a => a.Packages.Count > 0 && a.WitnessPath.Count > 0));
            while (queue.TryDequeue(out var parent))
            {
                foreach (var id in parent.DirectDependencies)
                {
                    if (assets.TryGetValue(id, out var child) && child.Packages.Count > 0 && child.Reason == BuildIncludeReason.Untracked)
                    {
                        child.Reason = BuildIncludeReason.DependencyOf;
                        child.WitnessPath = [.. parent.WitnessPath, id];
                        queue.Enqueue(child);
                    }
                }
            }
            var catalog = CreateRuntimeCatalog([], outputRoot, string.Empty);
            foreach (var placement in catalogRecords.Values.OrderBy(static p => p.Record.AssetId))
            {
                var record = CreateRuntimeCatalog([placement.Record], outputRoot, placement.Path).Records[0];
                record.Labels = [.. placement.Record.Labels];
                catalog.Records.Add(record);
            }
            Serializer.Save(Path.Combine(staging, runtimeCatalogFileName), catalog);
            var paths = manifest.Packages.Select(static p => p.FileName).ToArray();
            foreach (var package in manifest.Packages)
            {
                package.FileName = package.PackageId + OapFormat.FileExtension;
            }

            var validation = BuildDeliveryValidator.Validate(manifest, delivery, Path.Combine(staging, "manifest.json"));
            var issues = BuildIssues.Find(manifest, delivery, Path.Combine(staging, "manifest.json"));
            for (var i = 0; i < paths.Length; i++)
            {
                manifest.Packages[i].FileName = paths[i];
            }

            foreach (var issue in issues.Where(static i => i.Severity != BuildIssueSeverity.Info))
            {
                logger.LogWarning("{Issue}. Open Build Insights to fix it.", issue.Title);
            }

            if (validation.Failed)
            {
                foreach (var finding in validation.Findings)
                {
                    logger.LogError("Delivery validation {Rule}: {Code} {Path}", finding.RuleId, finding.Code,
                        finding.ProjectRelativePath);
                }

                throw new InvalidOperationException("Delivery validation failed; the build was not completed.");
            }

            promoting = true;
            foreach (var path in oldPaths)
            {
                if (File.Exists(path))
                {
                    File.Move(path, Path.Combine(backup, Path.GetFileName(path)));
                }
            }

            if (manifestPath.Length != 0)
            {
                if (File.Exists(manifestPath))
                {
                    File.Move(manifestPath, Path.Combine(backup, "manifest.json"));
                }
            }

            if (File.Exists(catalogPath))
            {
                File.Move(catalogPath, Path.Combine(backup, "catalog.json"));
            }

            foreach (var package in plan.Packages)
            {
                var file = package.PackageId + OapFormat.FileExtension;
                var path = Path.Combine(contentDirectory, file);
                File.Move(Path.Combine(staging, file), path);
                written.Add(path);
            }
            Serializer.Save(catalogPath, catalog);
            if (manifestPath.Length != 0)
            {
                BuildManifestEmitter.Save(manifestPath, manifest);
            }

            return new OapArchiveBuildResult(written.FirstOrDefault() ?? string.Empty, catalogPath, catalogRecords.Count)
            { Manifest = manifest };
        }
        catch
        {
            if (promoting)
            {
                foreach (var path in written)
                {
                    File.Delete(path);
                }

                var savedCatalog = Path.Combine(backup, "catalog.json");
                if (File.Exists(savedCatalog))
                {
                    File.Move(savedCatalog, catalogPath, overwrite: true);
                }

                var savedManifest = Path.Combine(backup, "manifest.json");
                if (manifestPath.Length != 0 && File.Exists(savedManifest))
                {
                    File.Move(savedManifest, manifestPath, overwrite: true);
                }

                foreach (var path in oldPaths)
                {
                    var saved = Path.Combine(backup, Path.GetFileName(path));
                    if (File.Exists(saved))
                    {
                        File.Move(saved, path, overwrite: true);
                    }
                }
            }

            throw;
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }
}

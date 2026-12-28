namespace Turian.Editor.Core;

static class BuildManifestEmitter
{
    internal static BuildManifest Inventory(string projectRoot, IReadOnlyList<AssetRecord> records, OapPackOptions options)
    {
        var byId = records.Where(static r => r.AssetId != Guid.Empty).GroupBy(static r => r.AssetId)
            .ToDictionary(static g => g.Key, static g => g.First());
        var children = byId.Values.Where(static r => r.ParentAssetId != Guid.Empty)
            .GroupBy(static r => r.ParentAssetId)
            .ToDictionary(static g => g.Key, static g => g.Select(static r => r.AssetId).ToArray());
        var assets = byId.Values.OrderBy(static r => r.AssetId).Select(record => new BuildManifestAsset
        {
            Id = record.AssetId,
            SourceGuid = SourceGuid(record, byId),
            ProjectRelativePath = SafeRelative(projectRoot, record.SourceRelativePath),
            AssetType = record.AssetTypeName,
            Labels = [.. record.Labels.Order(StringComparer.Ordinal)],
            DirectDependencies = [.. ProjectReferences(projectRoot, record, options.Target)
                .Union(children.GetValueOrDefault(record.AssetId) ?? []).Order()],
        }).ToList();
        var indexed = assets.ToDictionary(static a => a.Id);
        foreach (var asset in assets)
        {
            foreach (var id in asset.DirectDependencies)
            {
                if (indexed.TryGetValue(id, out var target))
                {
                    target.DirectDependents.Add(asset.Id);
                }
            }
        }
        AttributeRoots(indexed, options.StartupRoots);
        return new BuildManifest
        {
            EngineVersion = ProjectSettingsFiles.EngineVersionStamp,
            ProfileId = options.ProfileId,
            SourceRevision = options.SourceRevision ?? Environment.GetEnvironmentVariable("CI_COMMIT_SHA")
                ?? Environment.GetEnvironmentVariable("GITHUB_SHA"),
            Assets = assets,
        };
    }

    internal static void Save(string manifestPath, BuildManifest manifest)
    {
        var temporary = manifestPath + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, manifest, new JsonSerializerOptions { WriteIndented = true });
            }
            File.Move(temporary, manifestPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
    internal static void Write(string projectRoot, string manifestPath, string packagePath, string packageId,
        IReadOnlyList<AssetRecord> records, IReadOnlyList<AssetRecord> packed, OapPackOptions options,
        IReadOnlyDictionary<Guid, string> digests)
    {
        using var reader = OapReader.OpenFile(packagePath);
        var byId = records.Where(static r => r.AssetId != Guid.Empty).GroupBy(static r => r.AssetId)
            .ToDictionary(static g => g.Key, static g => g.First());
        foreach (var record in packed)
        {
            byId[record.AssetId] = record;
        }

        var children = byId.Values.Where(static r => r.ParentAssetId != Guid.Empty)
            .GroupBy(static r => r.ParentAssetId)
            .ToDictionary(static g => g.Key, static g => g.Select(static r => r.AssetId).ToArray());
        var assets = new List<BuildManifestAsset>();
        foreach (var record in byId.Values.OrderBy(static r => r.AssetId))
        {
            var asset = new BuildManifestAsset
            {
                Id = record.AssetId,
                SourceGuid = SourceGuid(record, byId),
                ProjectRelativePath = SafeRelative(projectRoot, record.SourceRelativePath),
                AssetType = record.AssetTypeName,
                DirectDependencies = ProjectReferences(projectRoot, record, options.Target),
            };
            if (children.TryGetValue(record.AssetId, out var childIds))
            {
                asset.DirectDependencies = [.. asset.DirectDependencies.Union(childIds).Order()];
            }

            if (reader.FindById(record.AssetId) is { } entry)
            {
                asset.RawBytes = checked((long)entry.UncompressedSize);
                asset.PackagedBytes = checked((long)entry.StoredSize);
                asset.CompressionMethod = entry.Compression.ToString().ToLowerInvariant()
                    + (entry.IsChunked ? "+chunked" : string.Empty);
                asset.Encrypted = entry.Encryption != OapEncryption.None;
                asset.Crc32 = entry.ContentCrc32;
                asset.ContentDigest = digests[record.AssetId];
                asset.Packages.Add(packageId);
                asset.OapDependencies = [.. reader.Dependencies(entry).Distinct().Order()];
            }
            assets.Add(asset);
        }

        var indexed = assets.ToDictionary(static a => a.Id);
        foreach (var asset in assets)
        {
            foreach (var dependency in asset.DirectDependencies)
            {
                if (indexed.TryGetValue(dependency, out var target))
                {
                    target.DirectDependents.Add(asset.Id);
                }
            }
        }

        foreach (var asset in assets)
        {
            asset.DirectDependents.Sort();
        }

        AttributeRoots(indexed, options.StartupRoots);

        var manifest = new BuildManifest
        {
            EngineVersion = ProjectSettingsFiles.EngineVersionStamp,
            ProfileId = options.ProfileId,
            SourceRevision = options.SourceRevision ?? Environment.GetEnvironmentVariable("CI_COMMIT_SHA")
                ?? Environment.GetEnvironmentVariable("GITHUB_SHA"),
            Packages = [new BuildManifestPackage
            {
                PackageId = packageId,
                FileName = Path.GetRelativePath(Path.GetDirectoryName(manifestPath)!, packagePath).Replace('\\', '/'),
                TotalPackagedBytes = new FileInfo(packagePath).Length,
                AssetCount = reader.Count,
            }],
            Assets = assets,
        };
        var temporary = manifestPath + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, manifest, new JsonSerializerOptions { WriteIndented = true });
            }

            File.Move(temporary, manifestPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    static Guid SourceGuid(AssetRecord record, IReadOnlyDictionary<Guid, AssetRecord> records)
    {
        var visited = new HashSet<Guid>();
        while (record.ParentAssetId != Guid.Empty && visited.Add(record.AssetId) &&
               records.TryGetValue(record.ParentAssetId, out var parent))
        {
            record = parent;
        }

        return record.AssetId;
    }

    static string SafeRelative(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            if (path.Contains(':'))
            {
                return string.Empty;
            }

            var relative = Path.GetRelativePath(root, Path.GetFullPath(path.Replace('\\', '/'), root));
            return Path.IsPathRooted(relative) || relative == ".." ||
                   relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                ? string.Empty : relative.Replace('\\', '/');
        }
        catch (ArgumentException) { return string.Empty; }
    }

    static List<Guid> ProjectReferences(string root, AssetRecord record, string? target)
    {
        var references = new HashSet<Guid>();
        if (record.ParentAssetId == Guid.Empty)
        {
            ReadReferences(root, record.SourceRelativePath, references);
        }

        var imported = target is not null && record.TargetArtifacts.TryGetValue(target, out var artifact) &&
                       !string.IsNullOrWhiteSpace(artifact) ? artifact : record.ImportedRelativePath;
        if (record.ParentAssetId != Guid.Empty || !string.Equals(imported, record.SourceRelativePath, StringComparison.Ordinal))
        {
            ReadReferences(root, imported, references);
        }

        references.Remove(record.AssetId);
        return [.. references.Order()];
    }

    static void ReadReferences(string root, string path, HashSet<Guid> references)
    {
        try
        {
            var relative = SafeRelative(root, path);
            if (relative.Length == 0)
            {
                return;
            }

            var fullPath = Path.Combine(root, relative);
            if (!File.Exists(fullPath))
            {
                return;
            }

            using var stream = File.OpenRead(fullPath);
            int first;
            do { first = stream.ReadByte(); } while (first is 9 or 10 or 13 or 32);
            if (first is not ('{' or '['))
            {
                return;
            }

            stream.Position = 0;
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 512 });
            var localIds = new HashSet<Guid>();
            Collect(document.RootElement, localIds, references, collectIds: true, variant: false);
            var found = new HashSet<Guid>();
            Collect(document.RootElement, localIds, found, collectIds: false, variant: false);
            references.UnionWith(found);
        }
        catch (JsonException)
        {
            // Binary imported payloads and non-JSON sources do not contain serialized project references.
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
    }

    static void Collect(JsonElement element, HashSet<Guid> localIds, HashSet<Guid> result, bool collectIds, bool variant)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Collect(item, localIds, result, collectIds, variant: false);
            }

            return;
        }
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String &&
                Guid.TryParse(property.Value.GetString(), out var id) && id != Guid.Empty)
            {
                if (collectIds && property.NameEquals("Id"))
                {
                    localIds.Add(id);
                }

                if (!collectIds && (property.NameEquals("AssetId") || variant && property.NameEquals("Base") ||
                    property.NameEquals("$ref") && !localIds.Contains(id)))
                {
                    result.Add(id);
                }
            }
            Collect(property.Value, localIds, result, collectIds, property.NameEquals("__Variant"));
        }
    }

    static void AttributeRoots(Dictionary<Guid, BuildManifestAsset> assets, IEnumerable<Guid> roots)
    {
        var queue = new Queue<BuildManifestAsset>();
        foreach (var root in roots.Distinct().Order())
        {
            if (!assets.TryGetValue(root, out var asset))
            {
                continue;
            }

            asset.Reason = BuildIncludeReason.ShippedRoot;
            asset.WitnessPath = [root];
            queue.Enqueue(asset);
        }
        while (queue.TryDequeue(out var parent))
        {
            foreach (var id in parent.DirectDependencies)
            {
                if (!assets.TryGetValue(id, out var child) || child.WitnessPath.Count != 0)
                {
                    continue;
                }

                child.Reason = BuildIncludeReason.DependencyOf;
                child.WitnessPath = [.. parent.WitnessPath, id];
                queue.Enqueue(child);
            }
        }
    }
}

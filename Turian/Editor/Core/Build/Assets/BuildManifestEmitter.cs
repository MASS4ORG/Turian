namespace Turian.Editor.Core;

static partial class BuildManifestEmitter
{
    // The localization runtime loads every asset of its own types without a reference.
    const string localizationTypes = "Turian.Engine.Localization.";

    // Data assets only the editor and the build read.
    static readonly Guid[] BuildOnlyTypeIds =
    [
        Guid.Parse(AssemblyDefinition.TypeIdValue), Guid.Parse(AssemblyDefinitionReference.TypeIdValue),
        Guid.Parse(BuildProfile.TypeIdValue), TypeRegistry.GetIdOrThrow(typeof(ProjectAsset)),
    ];

    [GeneratedRegex("(?<![0-9A-Za-z])(?:[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}|[0-9a-fA-F]{32})(?![0-9A-Za-z])")]
    private static partial Regex GuidText();

    // The folder of an installed brick in the brick store: "<id>@<archive hash or commit>".
    [GeneratedRegex("^([^@]+)@(?:sha256-[0-9a-f]{16}|[0-9a-f]{7,40})$")]
    private static partial Regex StoreFolder();

    // A quoted value that looks like a file name, as stylesheets and documents name each other.
    [GeneratedRegex("\"([^\"<>\r\n]+\\.[0-9A-Za-z]+)\"")]
    private static partial Regex QuotedPath();

    /// <summary>
    /// Whether a record never ships: a script, an assembly definition, a build profile or the project asset.
    /// </summary>
    internal static bool IsBuildOnlyRecord(AssetRecord record) =>
        IsScript(record) || BuildOnlyTypeIds.Contains(record.DataAssetPayloadTypeId);

    static bool IsScript(AssetRecord record)
    {
        var path = string.IsNullOrWhiteSpace(record.SourceRelativePath)
            ? record.ImportedRelativePath
            : record.SourceRelativePath;

        return !string.IsNullOrWhiteSpace(path) && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Describes every record that can ship, plus the project scripts referring to one, with references and include
    /// reasons but no package data; the first record of an id wins.
    /// </summary>
    internal static BuildManifest Inventory(
        string projectRoot, IEnumerable<AssetRecord> records, OapPackOptions options)
    {
        var byId = records.Where(static r => r.AssetId != Guid.Empty).GroupBy(static r => r.AssetId)
            .ToDictionary(static g => g.Key, static g => g.First());
        var listed = byId.Values.Where(static r => !IsBuildOnlyRecord(r)).OrderBy(static r => r.AssetId).ToList();
        var known = listed.Select(static r => r.AssetId).ToHashSet();
        var omitted = byId.Keys.Where(id => !known.Contains(id)).ToHashSet();
        var children = listed.Where(static r => r.ParentAssetId != Guid.Empty)
            .GroupBy(static r => r.ParentAssetId)
            .ToDictionary(static g => g.Key, static g => g.Select(static r => r.AssetId).ToArray());

        var paths = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in listed.Where(static r => r.ParentAssetId == Guid.Empty))
        {
            paths.TryAdd(ManifestPath(projectRoot, record.SourceRelativePath), record.AssetId);
        }

        var targets = new ReferenceTargets(known, paths);
        BuildManifestAsset Describe(AssetRecord record, List<Guid> dependencies) => new()
        {
            Id = record.AssetId,
            SourceGuid = SourceGuid(record, byId),
            ProjectRelativePath = ManifestPath(projectRoot, record.SourceRelativePath),
            AssetType = record.AssetTypeName,
            Labels = [.. record.Labels.Order(StringComparer.Ordinal)],
            DirectDependencies = dependencies,
        };

        var assets = listed.Select(record =>
        {
            var references = ProjectReferences(projectRoot, record, options.Target, targets);
            references.ExceptWith(omitted);
            references.UnionWith(children.GetValueOrDefault(record.AssetId) ?? []);
            return Describe(record, [.. references.Order()]);
        }).ToList();

        var scripts = new List<BuildManifestAsset>();
        foreach (var record in byId.Values.Where(IsScript).OrderBy(static r => r.AssetId))
        {
            if (!ManifestPath(projectRoot, record.SourceRelativePath).StartsWith("Assets/", StringComparison.Ordinal))
            {
                continue;
            }

            var references = ProjectReferences(projectRoot, record, options.Target, targets);
            references.IntersectWith(known);
            if (references.Count > 0)
            {
                scripts.Add(Describe(record, [.. references.Order()]));
            }
        }

        assets = [.. assets.Concat(scripts).OrderBy(static a => a.Id)];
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

        var localized = listed.Where(static r => r.AssetTypeName.StartsWith(localizationTypes, StringComparison.Ordinal))
            .Select(static r => r.AssetId);
        AttributeRoots(indexed, options.StartupRoots.Concat(localized), scripts);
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

    internal static void Write(string manifestPath, string packagePath, string packageId,
        BuildManifest manifest, IReadOnlyDictionary<Guid, string> digests)
    {
        using var reader = OapReader.OpenFile(packagePath);
        foreach (var asset in manifest.Assets)
        {
            if (reader.FindById(asset.Id) is { } entry)
            {
                asset.RawBytes = checked((long)entry.UncompressedSize);
                asset.PackagedBytes = checked((long)entry.StoredSize);
                asset.CompressionMethod = entry.Compression.ToString().ToLowerInvariant()
                    + (entry.IsChunked ? "+chunked" : string.Empty);
                asset.Encrypted = entry.Encryption != OapEncryption.None;
                asset.Crc32 = entry.ContentCrc32;
                asset.ContentDigest = digests[asset.Id];
                asset.Packages.Add(packageId);
                asset.OapDependencies = [.. reader.Dependencies(entry).Distinct().Order()];
            }
        }

        manifest.Packages.Add(new BuildManifestPackage
        {
            PackageId = packageId,
            FileName = Path.GetRelativePath(Path.GetDirectoryName(manifestPath)!, packagePath).Replace('\\', '/'),
            TotalPackagedBytes = new FileInfo(packagePath).Length,
            AssetCount = digests.Count,
        });
        Save(manifestPath, manifest);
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

    // A path that names neither the machine nor the brick version.
    internal static string ManifestPath(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (StoreFolder().Match(parts[i]) is { Success: true } brick)
            {
                return $"Packages/{brick.Groups[1].Value}/{string.Join('/', parts[(i + 1)..])}";
            }
        }

        // A colon marks a URL or another system's drive, except in this system's own full paths.
        if (!path.Contains(':') || Path.IsPathFullyQualified(path))
        {
            var relative = Path.GetRelativePath(root, Path.GetFullPath(path.Replace('\\', '/'), root));
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return relative.Replace('\\', '/');
            }
        }

        return parts.Length == 0 ? string.Empty : parts[^1];
    }

    static HashSet<Guid> ProjectReferences(string root, AssetRecord record, string? target, ReferenceTargets targets)
    {
        var references = new HashSet<Guid>();
        if (record.ParentAssetId == Guid.Empty)
        {
            ReadReferences(root, record.SourceRelativePath, references, targets);
        }

        var imported = target is not null && record.TargetArtifacts.TryGetValue(target, out var artifact) &&
                       !string.IsNullOrWhiteSpace(artifact) ? artifact : record.ImportedRelativePath;
        if (record.ParentAssetId != Guid.Empty ||
            !string.Equals(imported, record.SourceRelativePath, StringComparison.Ordinal))
        {
            ReadReferences(root, imported, references, targets);
        }

        references.Remove(record.AssetId);
        return references;
    }

    // Serialized references count even when their target is gone; other ids and paths only when they name an asset.
    static void ReadReferences(string root, string path, HashSet<Guid> references, ReferenceTargets targets)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(path.Replace('\\', '/'), root);
            if (!File.Exists(fullPath))
            {
                return;
            }

            using var stream = File.OpenRead(fullPath);
            Span<byte> head = stackalloc byte[1024];
            if (head[..stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)].Contains((byte)0))
            {
                return;
            }

            stream.Position = 0;
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            ReadNames(root, fullPath, text, references, targets);
            if (text.AsSpan().TrimStart() is not ['{' or '[', ..])
            {
                return;
            }

            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 512 });
            var localIds = new HashSet<Guid>();
            Collect(document.RootElement, localIds, references, collectIds: true, variant: false);
            Collect(document.RootElement, localIds, references, collectIds: false, variant: false);
        }
        catch (JsonException)
        {
            // Text that only looks like JSON holds no serialized references.
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
    }

    // Ids anywhere in the text, and quoted paths: from the project root, or beside a document or stylesheet.
    static void ReadNames(string root, string file, string text, HashSet<Guid> references, ReferenceTargets targets)
    {
        foreach (var match in GuidText().EnumerateMatches(text))
        {
            if (Guid.TryParse(text.AsSpan(match.Index, match.Length), out var id) && targets.Ids.Contains(id))
            {
                references.Add(id);
            }
        }

        var beside = Path.GetExtension(file).ToLowerInvariant() is ".ui" or ".pss" ? Path.GetDirectoryName(file) : null;
        foreach (Match match in QuotedPath().Matches(text))
        {
            var name = match.Groups[1].Value.Replace('\\', '/');
            if (targets.Paths.TryGetValue(name, out var id) || beside is not null &&
                targets.Paths.TryGetValue(ManifestPath(root, Path.Combine(beside, name)), out id))
            {
                references.Add(id);
            }
        }
    }

    static void Collect(
        JsonElement element, HashSet<Guid> localIds, HashSet<Guid> result, bool collectIds, bool variant)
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

    // Startup and settings roots first, so their shorter reason wins over a script naming the same asset.
    static void AttributeRoots(Dictionary<Guid, BuildManifestAsset> assets, IEnumerable<Guid> roots,
        IEnumerable<BuildManifestAsset> scripts)
    {
        var queue = new Queue<BuildManifestAsset>();
        void Spread()
        {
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

        foreach (var root in roots.Distinct().Order())
        {
            if (assets.TryGetValue(root, out var asset))
            {
                asset.Reason = BuildIncludeReason.ShippedRoot;
                asset.WitnessPath = [root];
                queue.Enqueue(asset);
            }
        }
        Spread();

        foreach (var script in scripts)
        {
            foreach (var id in script.DirectDependencies)
            {
                if (assets.TryGetValue(id, out var asset) && asset.WitnessPath.Count == 0)
                {
                    asset.Reason = BuildIncludeReason.ShippedRoot;
                    asset.WitnessPath = [script.Id, id];
                    queue.Enqueue(asset);
                }
            }
        }
        Spread();
    }

    // What text may name: every listed asset by id, and the files among them by project path.
    sealed record ReferenceTargets(HashSet<Guid> Ids, Dictionary<string, Guid> Paths);
}

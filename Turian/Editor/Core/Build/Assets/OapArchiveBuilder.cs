namespace Turian.Editor.Core;

/// <summary>
/// Options controlling how <see cref="OapArchiveBuilder"/> packs a project.
/// </summary>
public sealed class OapPackOptions
{
    /// <summary>Gets or sets the package name written into the manifest. Defaults to the project folder name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets the package version string written into the manifest.</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>Gets or sets how each asset is compressed; by default the smaller of storing and Zstandard.</summary>
    public OapCompressChoice Compression { get; set; } = OapCompressChoice.Smallest(OapCompression.Zstd);

    /// <summary>Gets or sets where blobs start, so large ones can be memory mapped or read with direct I/O.</summary>
    public OapAlignment Alignment { get; set; } = OapAlignment.Default;

    /// <summary>
    /// Gets or sets the size from which audio and assets of brick or game types are chunked into independently
    /// compressed blocks, so they can be streamed; 0 disables chunking. Chunking applies only when <see cref="Compression"/> uses a codec.
    /// </summary>
    public long StreamingChunkThreshold { get; set; } = 1024 * 1024;

    /// <summary>Gets or sets the block size of chunked assets.</summary>
    public int StreamingBlockSize { get; set; } = 64 * 1024;

    /// <summary>
    /// Gets or sets a passphrase; when set, every asset is encrypted with ChaCha20 and the
    /// key is never stored in the package.
    /// </summary>
    public string? Passphrase { get; set; }

    /// <summary>
    /// Gets or sets the build target whose artifact to pack for assets that bake one per
    /// target (textures). <see langword="null"/> packs each asset's primary artifact.
    /// </summary>
    public string? Target { get; set; }

    /// <summary>Gets the names of other packages this one requires, written into the manifest.</summary>
    public IList<string> Requires { get; } = [];

    /// <summary>Gets or sets the explicit build profile identifier, if any.</summary>
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>Gets or sets the source revision when supplied by the build environment.</summary>
    public string? SourceRevision { get; set; }

    /// <summary>Gets the explicitly configured startup asset IDs.</summary>
    public IList<Guid> StartupRoots { get; } = [];

    /// <summary>Gets or sets the authored package selection policy.</summary>
    public BuildDelivery? Delivery { get; set; }

    /// <summary>Gets or sets the platform identifier used by delivery rules.</summary>
    public string? Platform { get; set; }

    /// <summary>Gets or sets what stops the packing between two assets.</summary>
    public CancellationToken Cancellation { get; set; }
}

/// <summary>
/// Result of building an Open Asset Package.
/// </summary>
/// <param name="OapFilePath">The generated <c>.oap</c> file path.</param>
/// <param name="EntryCount">The number of packed assets.</param>
public sealed record OapArchiveBuildResult(string OapFilePath, int EntryCount)
{
    /// <summary>Gets the authored delivery manifest when one was built.</summary>
    public BuildManifest? Manifest { get; init; }
}

/// <summary>
/// Builds an Open Asset Package, and optionally a matching runtime catalog, from a
/// project's imported asset cache.
/// </summary>
public sealed partial class OapArchiveBuilder(ILogger logger)
{
    /// <summary>Labels an authoring asset whose runtime data is supplied by another asset.</summary>
    public const string EditorOnlyAssetLabel = "turian:editor-only";

    const string cacheDirectoryName = ".Cache";
    const string cacheCatalogFileName = "assetCatalog.json";
    const string contentDirectoryName = "Content";

    // Written beside the packages by earlier versions; an export removes it, as it names the build machine's folders.
    const string looseCatalogFileName = "assetCatalog.json";
    const string generatorName = "Turian";

    readonly ILogger logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>
    /// Packs every imported asset into <c>&lt;output&gt;/Content/&lt;name&gt;.oap</c>, with the
    /// <see cref="RuntimeCatalog"/> the game reads and without any path. Used by Export.
    /// </summary>
    /// <param name="projectRootPath">Absolute project root path.</param>
    /// <param name="outputRootPath">Absolute output directory.</param>
    /// <param name="options">Packing options, or <see langword="null"/> for defaults.</param>
    /// <returns>The build result.</returns>
    public OapArchiveBuildResult Build(string projectRootPath, string outputRootPath, OapPackOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRootPath);
        options ??= new OapPackOptions();

        var outputRoot = Path.GetFullPath(outputRootPath);
        var projectRoot = Path.GetFullPath(projectRootPath);
        var packageName = ResolvePackageName(options.Name, projectRoot);

        var contentDirectory = Path.Combine(outputRoot, contentDirectoryName);
        Directory.CreateDirectory(contentDirectory);

        var oapFilePath = Path.Combine(contentDirectory, packageName + OapFormat.FileExtension);

        var manifestPath = outputRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + ".build-manifest.json";
        if (Path.GetRelativePath(Path.Combine(projectRoot, cacheDirectoryName), outputRoot) is var cacheRelative &&
            cacheRelative != ".." && !cacheRelative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !Path.IsPathRooted(cacheRelative))
        {
            manifestPath = string.Empty;
        }

        if (options.Delivery is not null)
        {
            return BuildDeliveryPackages(projectRoot, outputRoot, contentDirectory, packageName, manifestPath, options);
        }

        RemovePreviousDelivery(manifestPath, contentDirectory);

        var count = Pack(projectRoot, oapFilePath, packageName, options, manifestPath, shipping: true);
        File.Delete(Path.Combine(contentDirectory, looseCatalogFileName));

        logger.LogInformation(
            "OAP package created with {EntryCount} asset(s) at {OapFilePath}",
            count,
            oapFilePath);

        return new OapArchiveBuildResult(oapFilePath, count);
    }

    /// <summary>
    /// Packs every imported asset into a single <c>.oap</c> file at an explicit path,
    /// without the <c>Content/</c> layout and without a runtime catalog. Entries keep their cache paths, so the
    /// package can be unpacked and inspected. Used by the CLI.
    /// </summary>
    /// <param name="projectRootPath">Absolute project root path.</param>
    /// <param name="oapFilePath">Absolute destination <c>.oap</c> path.</param>
    /// <param name="options">Packing options, or <see langword="null"/> for defaults.</param>
    /// <returns>The build result.</returns>
    public OapArchiveBuildResult BuildPackage(string projectRootPath, string oapFilePath, OapPackOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oapFilePath);
        options ??= new OapPackOptions();

        if (options.Delivery is not null)
        {
            throw new NotSupportedException("Delivery packages require the export content layout.");
        }

        var projectRoot = Path.GetFullPath(projectRootPath);
        var target = Path.GetFullPath(oapFilePath);
        var packageName = ResolvePackageName(
            options.Name ?? Path.GetFileNameWithoutExtension(target),
            projectRoot);

        var count = Pack(projectRoot, target, packageName, options,
            Path.ChangeExtension(target, ".build-manifest.json"), shipping: false);

        logger.LogInformation(
            "OAP package created with {EntryCount} asset(s) at {OapFilePath}",
            count,
            target);

        return new OapArchiveBuildResult(target, count);
    }

    int Pack(string projectRoot, string oapFilePath, string packageName, OapPackOptions options,
        string manifestPath, bool shipping)
    {
        var sourceCatalog = LoadSourceCatalog(projectRoot);
        var (writer, encryption) = CreateWriter(options);
        var childrenByParent = ChildrenByParent(sourceCatalog.Records);

        var packed = new List<AssetRecord>();
        var digests = new Dictionary<Guid, string>();
        foreach (var record in LoadOrder(sourceCatalog.Records))
        {
            if (record.AssetId == Guid.Empty || BuildManifestEmitter.IsBuildOnlyRecord(record))
            {
                continue;
            }

            var deps = childrenByParent.TryGetValue(record.AssetId, out var children) ? children : [];
            if (TryAdd(writer, record, projectRoot, options, encryption, deps, digests, shipping))
            {
                packed.Add(record);
            }
        }

        if (shipping)
        {
            AddCatalog(writer, packed, projectRoot, options, encryption);
        }

        writer.SetManifest(BuildManifest(packageName, options, options.Requires, shipping));
        if (manifestPath.Length != 0)
        {
            File.Delete(manifestPath);
        }

        writer.WriteToFile(oapFilePath);
        if (manifestPath.Length != 0)
        {
            var manifest = BuildManifestEmitter.Inventory(projectRoot, packed.Concat(sourceCatalog.Records), options);
            // A passphrase someone typed for a package of their own is not written down.
            manifest.ContentKey = shipping ? options.Passphrase : null;
            BuildManifestEmitter.Write(manifestPath, oapFilePath, packageName, manifest, digests);
        }

        return packed.Count;
    }

    static void AddCatalog(OapWriter writer, IEnumerable<AssetRecord> packed, string projectRoot, OapPackOptions options,
        OapEncryption encryption)
    {
        var catalog = new RuntimeCatalog();
        foreach (var record in packed.OrderBy(static r => r.AssetId))
        {
            catalog.Add(record, BuildManifestEmitter.ManifestPath(projectRoot, record.SourceRelativePath));
        }

        writer.Add(RuntimeCatalog.EntryId, catalog.ToBytes(), compression: options.Compression, encryption: encryption);
    }

    static (OapWriter Writer, OapEncryption Encryption) CreateWriter(OapPackOptions options)
    {
        var writer = new OapWriter { Alignment = options.Alignment };
        if (string.IsNullOrEmpty(options.Passphrase))
        {
            return (writer, OapEncryption.None);
        }

        writer.SetKey(OapCrypto.DeriveKey(options.Passphrase));
        return (writer, OapEncryption.ChaCha20);
    }

    static Dictionary<Guid, Guid[]> ChildrenByParent(IEnumerable<AssetRecord> records) => records
        .Where(static r => r.ParentAssetId != Guid.Empty)
        .GroupBy(static r => r.ParentAssetId)
        .ToDictionary(static g => g.Key, static g => g.Select(static r => r.AssetId).ToArray());

    static AssetCatalog LoadSourceCatalog(string projectRoot)
    {
        if (!Directory.Exists(projectRoot))
        {
            throw new DirectoryNotFoundException($"Project root was not found: {projectRoot}");
        }

        var sourceCatalogPath = Path.Combine(projectRoot, cacheDirectoryName, cacheCatalogFileName);
        if (!File.Exists(sourceCatalogPath))
        {
            throw new FileNotFoundException(
                "Asset cache catalog was not found. Import assets before packing.",
                sourceCatalogPath);
        }

        return Serializer.Load<AssetCatalog>(sourceCatalogPath) ?? new AssetCatalog();
    }

    bool TryAdd(OapWriter writer, AssetRecord record, string projectRoot, OapPackOptions options,
        OapEncryption encryption, Guid[] deps, Dictionary<Guid, string> digests, bool shipping)
    {
        options.Cancellation.ThrowIfCancellationRequested();
        if (record.Labels.Contains(EditorOnlyAssetLabel, StringComparer.Ordinal))
        {
            return false;
        }

        var payloadPath = ResolvePayloadPath(record, projectRoot, options.Target);
        if (string.IsNullOrWhiteSpace(payloadPath) || !File.Exists(payloadPath))
        {
            logger.LogWarning(
                "Skipping asset {Source}: imported payload could not be resolved ({Target})",
                ImportLogNames.Source(record.SourceRelativePath, record.AssetId, projectRoot),
                ImportLogNames.Relative(record.ImportedRelativePath, projectRoot));
            return false;
        }

        var payload = File.ReadAllBytes(payloadPath);
        digests.Add(record.AssetId, Convert.ToHexStringLower(SHA256.HashData(payload)));
        var assetType = ClassifyAssetType(record.AssetTypeName, payloadPath);
        writer.Add(
            record.AssetId,
            payload,
            virtualPath: shipping ? string.Empty : NormalizeVirtualPath(record.ImportedRelativePath),
            assetType: (byte)assetType,
            compression: CompressionFor(assetType, payload.Length, options),
            encryption: encryption,
            dependencies: deps);
        return true;
    }

    // Blobs are written in this order: each parent asset followed by its children (a model and its meshes,
    // materials and textures), so loading one reads one contiguous stretch of the package.
    static IEnumerable<AssetRecord> LoadOrder(IEnumerable<AssetRecord> records) => records
        .OrderBy(static r => r.ParentAssetId == Guid.Empty ? r.AssetId : r.ParentAssetId)
        .ThenBy(static r => r.ParentAssetId != Guid.Empty)
        .ThenBy(static r => r.AssetId);

    static OapCompressChoice CompressionFor(OapAssetType type, long length, OapPackOptions options) =>
        type is OapAssetType.Audio or OapAssetType.Other && options.StreamingChunkThreshold > 0 && length >= options.StreamingChunkThreshold
        && options.Compression.Codec != OapCompression.Store
            ? OapCompressChoice.Chunked(options.Compression.Codec, options.StreamingBlockSize,
                options.Compression.Level)
            : options.Compression;

    static string ResolvePackageName(string? requested, string projectRoot)
    {
        var name = string.IsNullOrWhiteSpace(requested)
            ? new DirectoryInfo(projectRoot).Name
            : requested;

        var cleaned = new string([.. name.Trim().Select(static c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)]);
        return string.IsNullOrWhiteSpace(cleaned) ? "assets" : cleaned;
    }

    static string ResolvePayloadPath(AssetRecord record, string projectRoot, string? target)
    {
        var path = ResolveArtifactPath(record, projectRoot, target);
        return record.Labels.Contains(EditorOnlyAssetLabel, StringComparer.Ordinal) ||
            IsNativeAuthoringDocument(path) || IsModelGeometry(record.AssetTypeName) && !IsGltfGeometry(path)
            ? string.Empty : path;
    }

    static bool IsNativeAuthoringDocument(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".blend" or ".max";

    static bool IsModelGeometry(string typeName) =>
        typeName == typeof(ModelAsset).FullName || typeName == typeof(ModelImportAsset).FullName ||
        typeName == typeof(ModelAssetMeta).FullName;

    static string ResolveArtifactPath(AssetRecord record, string projectRoot, string? target)
    {
        if (target is not null &&
            record.TargetArtifacts.TryGetValue(target, out var targetArtifact) &&
            !string.IsNullOrWhiteSpace(targetArtifact))
        {
            return Rooted(targetArtifact, projectRoot);
        }

        if (!string.IsNullOrWhiteSpace(record.ImportedRelativePath))
        {
            return Rooted(record.ImportedRelativePath, projectRoot);
        }

        return string.IsNullOrWhiteSpace(record.SourceRelativePath)
            ? string.Empty
            : Rooted(record.SourceRelativePath, projectRoot);
    }

    static string Rooted(string path, string root) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(root, path));

    static string NormalizeVirtualPath(string path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Replace('\\', '/');

    static OapAssetType ClassifyAssetType(string assetTypeName, string payloadPath)
    {
        var name = assetTypeName;
        if (name.Contains("Texture", StringComparison.OrdinalIgnoreCase) ||
            payloadPath.EndsWith(Ktx2Reader.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            return OapAssetType.Texture;
        }

        if (name.Contains("Mesh", StringComparison.OrdinalIgnoreCase) ||
            IsGltfGeometry(payloadPath))
        {
            return OapAssetType.Mesh;
        }

        return ClassifyMetadataType(name);
    }

    static bool IsGltfGeometry(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".glb" or ".gltf";

    static OapAssetType ClassifyMetadataType(string name)
    {
        ReadOnlySpan<(string Name, OapAssetType Type)> types =
        [
            ("Material", OapAssetType.Material), ("Prefab", OapAssetType.Prefab), ("Scene", OapAssetType.Scene),
            ("Audio", OapAssetType.Audio), ("Sound", OapAssetType.Audio),
        ];
        foreach (var type in types)
        {
            if (name.Contains(type.Name, StringComparison.OrdinalIgnoreCase))
            {
                return type.Type;
            }
        }

        return string.IsNullOrWhiteSpace(name) ? OapAssetType.Unknown : OapAssetType.Other;
    }

    static byte[] BuildManifest(string name, OapPackOptions options, IEnumerable<string> requires, bool shipping)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("name", name);
            json.WriteString("version", options.Version);
            if (!shipping)
            {
                json.WriteString("generator", $"{generatorName} {typeof(OapArchiveBuilder).Assembly.GetName().Version}");
            }

            json.WriteStartArray("requires");
            foreach (var required in requires)
            {
                json.WriteStringValue(required);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return stream.ToArray();
    }
}

namespace Turian.Engine.Core;

/// <summary>
/// What a game knows about the assets of one package, stored inside that package as the entry <see cref="EntryId"/>
/// and so compressed and encrypted like the assets themselves. It names no file, folder or importer: assets the game
/// finds by path are matched through <see cref="HashPath(string)"/>.
/// </summary>
public sealed class RuntimeCatalog
{
    /// <summary>The format this engine writes and reads.</summary>
    public const int CurrentVersion = 2;

    /// <summary>The package entry holding the catalog; it is not an asset.</summary>
    public static readonly Guid EntryId = new("6a1f0c52-7d0e-4b53-9d0c-2f1f7f1f5e8b");

    const ulong emptyHash = 14695981039346656037;

    /// <summary>Gets or sets the format version.</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Gets or sets the package's assets.</summary>
    public List<RuntimeCatalogAsset> Assets { get; set; } = [];

    /// <summary>Adds an asset, keeping only what a running game reads.</summary>
    /// <param name="record">The project's record.</param>
    /// <param name="projectPath">The source's path in the project, which is hashed and not stored.</param>
    public void Add(AssetRecord record, string projectPath)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(projectPath);
        // Parts of a model share its source file, whose path stands for the model alone.
        var path = record.ParentAssetId == Guid.Empty ? projectPath : string.Empty;
        Assets.Add(new RuntimeCatalogAsset
        {
            Id = record.AssetId,
            Type = record.AssetTypeName,
            PayloadType = record.DataAssetPayloadTypeId,
            Labels = record.Labels.Count == 0 ? null : [.. record.Labels],
            Extension = path.Length == 0 ? null : Path.GetExtension(path),
            Folder = path.Length == 0 ? 0 : HashFolder(path),
            Path = path.Length == 0 ? 0 : HashPath(path),
        });
    }

    /// <summary>Writes the catalog as the bytes of its package entry.</summary>
    /// <returns>UTF-8 JSON.</returns>
    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, RuntimeCatalogJsonContext.Default.RuntimeCatalog);

    /// <summary>Reads the catalog a package carries.</summary>
    /// <param name="reader">The package, with its key set when it is encrypted.</param>
    /// <returns>The catalog, or <c>null</c> when the package has none, as an overlay that only replaces content.</returns>
    /// <exception cref="InvalidDataException">The catalog was written for another engine version.</exception>
    public static RuntimeCatalog? Read(OapReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.FindById(EntryId) is not { } entry)
        {
            return null;
        }

        var catalog = JsonSerializer.Deserialize(reader.ReadAsset(entry), RuntimeCatalogJsonContext.Default.RuntimeCatalog);
        return catalog is { Version: CurrentVersion, Assets: not null }
            ? catalog
            : throw new InvalidDataException("The package's asset catalog has an unsupported format; export the game again.");
    }

    /// <summary>Hashes a project path, ignoring case and the kind of slash.</summary>
    /// <param name="path">The path from the project root, such as <c>Assets/UI/menu.ui</c>.</param>
    /// <returns>The hash.</returns>
    public static ulong HashPath(string path) => HashPath(emptyHash, path);

    /// <summary>
    /// Hashes a path inside a folder known only by its hash. The hash (FNV-1a) reads one character after another, so
    /// continuing from the folder's gives the hash of the whole path.
    /// </summary>
    /// <param name="folder">The <see cref="RuntimeCatalogAsset.Folder"/> of the asset beside the path.</param>
    /// <param name="path">The path relative to that folder.</param>
    /// <returns>The hash.</returns>
    public static ulong HashPath(ulong folder, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (var character in path)
        {
            folder = (folder ^ (character == '\\' ? '/' : char.ToLowerInvariant(character))) * 1099511628211;
        }

        return folder;
    }

    static ulong HashFolder(string path) => HashPath(path[..(path.LastIndexOfAny(['/', '\\']) + 1)]);
}

/// <summary>One asset of a <see cref="RuntimeCatalog"/>.</summary>
public sealed class RuntimeCatalogAsset
{
    /// <summary>Gets or sets the asset id, which is also its package entry.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the asset metadata type to create.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Gets or sets the payload type of a data asset.</summary>
    public Guid PayloadType { get; set; }

    /// <summary>Gets or sets the labels the game preloads assets by.</summary>
    public List<string>? Labels { get; set; }

    /// <summary>Gets or sets the source's file extension, which picks a decoder for formats such as audio.</summary>
    public string? Extension { get; set; }

    /// <summary>Gets or sets the hash of the source's folder, for paths written relative to the asset.</summary>
    public ulong Folder { get; set; }

    /// <summary>Gets or sets the <see cref="RuntimeCatalog.HashPath(string)"/> of the source.</summary>
    public ulong Path { get; set; }
}

/// <summary>Build-time JSON metadata for the catalog read before game assemblies or assets are activated.</summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(RuntimeCatalog))]
sealed partial class RuntimeCatalogJsonContext : JsonSerializerContext;

namespace Turian.Editor.Core;

/// <summary>Records the contents and project references of a build.</summary>
[PublicAPI]
public sealed class BuildManifest
{
    /// <summary>The supported manifest format.</summary>
    public const int CurrentFormatVersion = 1;
    /// <summary>Gets or sets the schema version.</summary>
    [JsonRequired] public int FormatVersion { get; set; } = CurrentFormatVersion;
    /// <summary>Gets or sets the engine version.</summary>
    [JsonRequired] public string EngineVersion { get; set; } = string.Empty;
    /// <summary>Gets or sets the profile identifier, or an empty string when no profile applies.</summary>
    [JsonRequired] public string ProfileId { get; set; } = string.Empty;
    /// <summary>Gets or sets the source revision when known.</summary>
    public string? SourceRevision { get; set; }
    /// <summary>
    /// Gets or sets the passphrase of an exported game's packages, for <c>turian-cli oap --key</c> and patches. This
    /// is one reason the manifest never ships.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentKey { get; set; }
    /// <summary>Gets or sets the packages in the build.</summary>
    [JsonRequired] public List<BuildManifestPackage> Packages { get; set; } = [];
    /// <summary>Gets or sets the project assets.</summary>
    [JsonRequired] public List<BuildManifestAsset> Assets { get; set; } = [];

    /// <summary>Loads a manifest and rejects unsupported formats.</summary>
    public static BuildManifest Load(string path)
    {
        using var stream = File.OpenRead(path);
        BuildManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BuildManifest>(stream)
                ?? throw new InvalidDataException("Build manifest is empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Build manifest has invalid JSON or fields.", error);
        }
        if (manifest.FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidDataException($"Unsupported build manifest version {manifest.FormatVersion}.");
        }

        if (manifest.EngineVersion is null || manifest.ProfileId is null || manifest.Packages is null || manifest.Assets is null ||
            manifest.Packages.Any(static p => p is null || p.PackageId is null || p.FileName is null ||
                p.TotalPackagedBytes < 0 || p.AssetCount < 0) ||
            manifest.Assets.Any(static a => a is null || a.Packages is null || a.Labels is null || a.DirectDependencies is null ||
                a.DirectDependents is null || a.WitnessPath is null || a.OapDependencies is null ||
                a.ProjectRelativePath is null || a.AssetType is null || a.ContentDigest is null ||
                a.CompressionMethod is null || a.RawBytes < 0 || a.PackagedBytes < 0 ||
                !Enum.IsDefined(a.Reason)))
        {
            throw new InvalidDataException("Build manifest has invalid fields.");
        }

        return manifest;
    }
}

/// <summary>Describes an output package.</summary>
[PublicAPI]
public sealed class BuildManifestPackage
{
    /// <summary>Gets or sets the delivery role.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public BuildPackageRole Role { get; set; }
    /// <summary>Gets or sets package IDs required before mounting.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Requires { get; set; }
    /// <summary>Gets or sets intentionally shadowed asset IDs.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Guid>? Overrides { get; set; }
    /// <summary>Gets or sets the package identifier.</summary>
    public string PackageId { get; set; } = string.Empty;
    /// <summary>Gets or sets the path relative to the manifest.</summary>
    public string FileName { get; set; } = string.Empty;
    /// <summary>Gets or sets the complete on-disk package size.</summary>
    public long TotalPackagedBytes { get; set; }
    /// <summary>Gets or sets the number of packed assets.</summary>
    public int AssetCount { get; set; }
}

/// <summary>Explains the primary reason an asset is included.</summary>
public enum BuildIncludeReason
{
    /// <summary>An explicitly configured root.</summary>
    ShippedRoot,
    /// <summary>Reached from an explicitly configured root.</summary>
    DependencyOf,
    /// <summary>Selected by a package rule.</summary>
    PackageContents,
    /// <summary>Selected by a platform rule.</summary>
    PlatformIncluded,
    /// <summary>No known inclusion rule.</summary>
    Untracked
}

/// <summary>Describes one project asset and its package entry.</summary>
[PublicAPI]
public sealed class BuildManifestAsset
{
    /// <summary>Gets or sets the package asset identifier.</summary>
    public Guid Id { get; set; }
    /// <summary>Gets or sets the source asset identifier.</summary>
    public Guid SourceGuid { get; set; }
    /// <summary>Gets or sets the source path relative to the project.</summary>
    public string ProjectRelativePath { get; set; } = string.Empty;
    /// <summary>Gets or sets the asset type.</summary>
    public string AssetType { get; set; } = string.Empty;
    /// <summary>Gets or sets the size of the bytes supplied to the writer.</summary>
    public long RawBytes { get; set; }
    /// <summary>Gets or sets the stored blob size.</summary>
    public long PackagedBytes { get; set; }
    /// <summary>Gets or sets the actual compression method.</summary>
    public string CompressionMethod { get; set; } = string.Empty;
    /// <summary>Gets or sets whether the blob is encrypted.</summary>
    public bool Encrypted { get; set; }
    /// <summary>Gets or sets the plaintext CRC-32.</summary>
    public uint Crc32 { get; set; }
    /// <summary>Gets or sets the SHA-256 of the writer input.</summary>
    public string ContentDigest { get; set; } = string.Empty;
    /// <summary>Gets or sets package identifiers containing the asset.</summary>
    public List<string> Packages { get; set; } = [];
    /// <summary>Gets or sets the stored size of each package placement.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, long>? PackageMetrics { get; set; }
    /// <summary>Gets or sets the planner's inclusion reason for each package placement.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? PackageAttribution { get; set; }
    /// <summary>Gets or sets the labels available for package selection.</summary>
    public List<string> Labels { get; set; } = [];
    /// <summary>Gets or sets the inclusion reason.</summary>
    public BuildIncludeReason Reason { get; set; } = BuildIncludeReason.Untracked;
    /// <summary>Gets or sets direct project references, including missing IDs.</summary>
    public List<Guid> DirectDependencies { get; set; } = [];
    /// <summary>Gets or sets direct project dependents.</summary>
    public List<Guid> DirectDependents { get; set; } = [];
    /// <summary>Gets or sets one path from a configured root.</summary>
    public List<Guid> WitnessPath { get; set; } = [];
    /// <summary>Gets or sets the dependencies in the package index.</summary>
    public List<Guid> OapDependencies { get; set; } = [];
}

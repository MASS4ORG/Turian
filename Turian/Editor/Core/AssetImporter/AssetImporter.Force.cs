namespace Turian.Editor.Core;

public sealed partial class AssetImporter
{
    /// <summary>
    /// Imports the asset at <paramref name="filePath"/> again from its source, clearing its import directory and
    /// registering its children, even when the cached import is current.
    /// </summary>
    /// <param name="filePath">The asset's source file.</param>
    public void ForceReimport(string filePath)
    {
        lock (syncRoot)
        {
            EnsureAssetImported(filePath, overwriteExisting: true, force: true);
        }
    }

    /// <summary>
    /// The manifest of the import an asset can keep, mounting its brick's bake when the cache is stale; null when
    /// it must be imported, which a forced scan decides for every asset its brick's bake does not serve.
    /// </summary>
    ImportedAssetManifest? ReusableManifest(Asset asset, string sourceFilePath, ImportedAssetManifest? existing,
        (string SourceHash, string SettingsHash, int ImporterVersion) stamp, bool force)
    {
        if (force && !IsServedByVerifiedBake(asset.Id, sourceFilePath))
        {
            return null;
        }

        var directory = GetAssetImportDirectory(asset.Id);
        if (!CanReuseImport(existing, stamp.SourceHash, stamp.SettingsHash, stamp.ImporterVersion, directory)
            && MountBake(asset.Id, sourceFilePath, directory, stamp.SourceHash, stamp.SettingsHash,
                stamp.ImporterVersion) is { } mounted)
        {
            existing = mounted;
        }

        return CanReuseImport(existing, stamp.SourceHash, stamp.SettingsHash, stamp.ImporterVersion, directory)
            ? existing : null;
    }

    /// <summary>
    /// A forced import skips an asset its brick's bake serves and that bake still matches its source, so the mounted
    /// import stays; a stale or damaged bake is imported like any other asset.
    /// </summary>
    bool IsServedByVerifiedBake(Guid assetId, string sourceFilePath) =>
        FindBake(sourceFilePath, assetId) is { } payload && VerifyBake(payload.Bake, assetId, sourceFilePath);
}

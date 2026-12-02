namespace Turian.Editor.Core;

public sealed partial class AssetImporter
{
    /// <summary>Repairs missing cached artifacts before a headless host loads assets.</summary>
    /// <returns>Whether the catalog required an asset scan.</returns>
    public static bool RepairCachedCatalog(AssetDatabase database, IAppSettings settings, ILogger logger)
    {
        if (!database.GetAssetsSnapshot().Any(NeedsCatalogRepair))
        {
            return false;
        }

        logger.LogInformation("Refreshing incomplete asset cache of the project {Project}",
            Path.GetFileName(Path.TrimEndingDirectorySeparator(settings.ProjectAbsoluteDir)));
        using var importer = new AssetImporter(logger, database, new SettingsService());
        importer.GenerateMetaFiles(settings.AssetsAbsoluteDir);
        return true;
    }

    static bool NeedsCatalogRepair(AssetRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.ImportedRelativePath))
        {
            return false;
        }

        if (!File.Exists(Path.Combine(record.ProjectRootPath, record.SourceRelativePath)))
        {
            return false;
        }

        return !File.Exists(record.ResolveContentPath());
    }
}

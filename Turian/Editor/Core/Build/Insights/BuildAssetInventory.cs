namespace Turian.Editor.Core;

/// <summary>A build manifest found among a project's exports.</summary>
/// <param name="Path">The manifest file.</param>
/// <param name="DisplayName">Its place below <c>Output</c>, such as <c>Client · Game</c>.</param>
/// <param name="WrittenUtc">When the build wrote it.</param>
[PublicAPI]
public sealed record BuildManifestFile(string Path, string DisplayName, DateTime WrittenUtc);

/// <summary>Finds what a project ships: the assets as imported now, and the manifests of past builds.</summary>
[PublicAPI]
public static class BuildAssetInventory
{
    const string manifestSuffix = ".build-manifest.json";

    /// <summary>
    /// Describes the imported assets as a build of the profile would see them, before packaging. Safe to call from a
    /// background thread, as it leaves <paramref name="settings"/> unchanged.
    /// </summary>
    /// <param name="settings">The project.</param>
    /// <param name="profile">The build profile, or null for the project's own settings.</param>
    /// <param name="logger">Receives packaging messages.</param>
    /// <returns>A manifest whose packable assets are in one candidate package.</returns>
    /// <exception cref="FileNotFoundException">The project has no asset catalog yet.</exception>
    public static BuildManifest Read(BuildAppSettings settings, BuildProfile? profile, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var project = new BuildAppSettings { ProjectAbsoluteDir = settings.ProjectAbsoluteDir, Title = settings.Title };
        ProjectSettingsLoader.LoadFromSources(project, profile);
        var options = new OapPackOptions
        {
            Target = BuildPlatforms.For(profile).TextureTarget,
            ProfileId = profile?.Id.ToString("D") ?? string.Empty,
        };
        AddStartupRoots(options, project, profile);
        return new OapArchiveBuilder(logger).Inventory(project.ProjectAbsoluteDir, options);
    }

    /// <summary>Adds the assets every build starts from: the effective settings and the startup scene.</summary>
    /// <param name="options">The packing options to fill.</param>
    /// <param name="settings">The project, with its settings loaded.</param>
    /// <param name="profile">The profile overriding settings, if any.</param>
    public static void AddStartupRoots(OapPackOptions options, IAppSettings settings, BuildProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        foreach (var source in ProjectSettingsLoader.EffectiveSources(settings.AssetsAbsoluteDir, profile))
        {
            options.StartupRoots.Add(source.AssetId);
        }

        if (settings.Get<PlayerSettings>().StartupScene is { IsEmpty: false } startup)
        {
            options.StartupRoots.Add(startup.AssetId);
        }
    }

    /// <summary>The manifests of the builds exported below the project's <c>Output</c> folder, newest first.</summary>
    /// <param name="projectRoot">The project folder.</param>
    public static IReadOnlyList<BuildManifestFile> FindBuilds(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var output = Path.Combine(projectRoot, "Output");
        if (!Directory.Exists(output))
        {
            return [];
        }

        return [.. Directory.EnumerateFiles(output, "*" + manifestSuffix, SearchOption.AllDirectories)
            .Select(path => new BuildManifestFile(path,
                Path.GetRelativePath(output, path)[..^manifestSuffix.Length].Replace('\\', '/').Replace("/", " · "),
                File.GetLastWriteTimeUtc(path)))
            .OrderByDescending(static build => build.WrittenUtc)
            .ThenBy(static build => build.Path, StringComparer.Ordinal)];
    }

    /// <summary>The short name to show for an asset type, such as "Data asset" for "Turian.Engine.Core.DataAssetAsset".</summary>
    /// <param name="assetType">The full name of the asset type.</param>
    public static string TypeName(string assetType)
    {
        var name = assetType[(assetType.LastIndexOf('.') + 1)..];
        if (name.Length > 5 && name.EndsWith("Asset", StringComparison.Ordinal))
        {
            name = name[..^5];
        }

        return name switch
        {
            "" or "Asset" => "Other file",
            "UiFont" => "Font",
            "ModelImport" => "Model",
            "UiDocument" => "UI document",
            "UiStyleSheet" => "UI style sheet",
            _ => string.Concat(name.Select(static (c, i) =>
                i > 0 && char.IsUpper(c) ? $" {char.ToLowerInvariant(c)}" : c.ToString())),
        };
    }
}

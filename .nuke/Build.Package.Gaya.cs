namespace Build;

/// <summary>Packages Gaya on its own: a workbench for people who do not have .NET installed.</summary>
sealed partial class Build
{
    AbsolutePath PublishedGayaDirectory => TransientDirectory / "publish" / $"gaya-{RuntimeIdentifier}";

    AbsolutePath GayaArchive => ArtifactsDirectory / $"Gaya-{Version}-{RuntimeIdentifier}.zip";

    /// <summary>
    /// Publishes Gaya with the .NET runtime inside and zips it. It is not trimmed: plugins can call any framework API.
    /// </summary>
    public Target GayaPackage => td => td
        .DependsOn(Restore)
        .Executes(() =>
        {
            var application = PublishedGayaDirectory / $"Gaya-{Version}";
            PublishedGayaDirectory.CreateOrCleanDirectory();
            _ = DotNetPublish(settings => WithMsBuildProperties(settings
                .SetNoLogo(true)
                .SetProject(Solution.AllProjects.Single(static project => project.Name == "Gaya.App"))
                .SetConfiguration(Config)
                .SetOutput(application)
                .SetRuntime(RuntimeIdentifier)
                .SetSelfContained(true)
                .SetProperty("SatelliteResourceLanguages", "en")
                .SetVersion(Version)
                .SetAssemblyVersion(Version)
                .SetInformationalVersion(Version)));

            ArtifactsDirectory.CreateDirectory();
            GayaArchive.DeleteFile();
            PublishedGayaDirectory.ZipTo(GayaArchive, filter: static file => !file.HasExtension("pdb", "xml"),
                compressionLevel: CompressionLevel.Optimal, fileMode: FileMode.Create);
        });

    /// <summary>Renders a frame with the packaged Gaya where no .NET can be found.</summary>
    void SmokeTestGaya(AbsolutePath extracted)
    {
        ZipFile.ExtractToDirectory(GayaArchive, extracted);
        var frame = extracted / "gaya.png";
        var start = PackagedLauncherStart(extracted / $"Gaya-{Version}", extracted, "gaya", ["--dump", frame, "800x600"]);
        start.Environment["DOTNET_ROOT"] = extracted;
        RunToExit(start);
        Check(frame.FileExists(), "The packaged Gaya did not render a frame.");
    }
}

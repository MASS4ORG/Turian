namespace Build;

/// <summary>
/// Defines project-specific settings and feature hooks for the shared MASS4 build.
/// </summary>
sealed partial class Build
{
    const string ProductName = "Turian";
    const string InstallDirectoryName = "Gaya";
    const string DefaultGithubRepository = "MASS4ORG/Turian";
    const string DefaultGitlabProjectPath = "MASS4ORG/Turian";
    const string ReleaseBotEmail = "massa+github@brunomassa.com";

    /// <summary>Every NuGet package ID must start with this; empty accepts any.</summary>
    const string NuGetPackagePrefix = "MASS4.";

    const bool DefaultPublishSelfContained = false;
    const bool DefaultPublishSingleFile = false;
    const bool DefaultPublishTrimmed = false;

    string DefaultConfiguration => IsLocalBuild ? ConfigurationOptions.Debug : ConfigurationOptions.Release;
    const string TestReportArgument = "--report-xunit-trx";

    [Parameter("skip-e2e (default: false): leave out the slow end-to-end tests, for quick local iteration")]
    readonly bool SkipE2E;

    partial void ConfigureTests(ref DotNetTestSettings settings)
    {
        if (SkipE2E)
        {
            settings = settings.AddProcessAdditionalArguments("--filter-not-trait", "Category=E2E");
        }

        // Minimal drops the per-test "skipped" lines; failures and the summary still print. Needs SDK 11.
        if (Verbosity is Verbosity.Quiet or Verbosity.Minimal)
        {
            settings = settings.AddProcessAdditionalArguments("--output", "Minimal");
        }
    }

    const string PackageAuthors = "Bruno Massa";
    const string PackageCopyrightOwner = "Bruno Massa";
    const string PackageProjectUrl = "https://turian.mass4.org/";
    const string PackageRepositoryUrl = "https://github.com/MASS4ORG/Turian.git";
    const string PackageTags = "game engine gamedev vulkan";

    /// <summary>The runnable products. The solution also has test and build-host executables that must not ship.</summary>
    IEnumerable<Project> ReleaseProjects => [Solution.Editor.Turian_Editor_CLI, Solution.Editor.Turian_Editor_Studio];

    AbsolutePath PublishedInstallDirectory => PublishDir / InstallDirectoryName;
    AbsolutePath PublishedApplicationDirectory => PublishedInstallDirectory / Version;

    AbsolutePath PublishOutput(Project project) => PublishedApplicationDirectory / "lib";

    static string InstallMarker(string method) => JsonSerializer.Serialize(new { method });

    [Parameter("Build against the published packages, ignoring local checkouts from Directory.Build.local.props")]
    readonly bool NoLocalPackages;

    /// <summary>
    /// Builds against the published packages even when Directory.Build.local.props points at local checkouts;
    /// switching modes needs a fresh restore. Pack and publish refuse or warn without it (Directory.Build.targets).
    /// </summary>
    Dictionary<string, object> MsBuildProperties => new()
    {
        ["NoLocalPackages"] = NoLocalPackages,
        ["SkipShaders"] = SkipShaders,
    };

    Target[] RestoreDependencies => [];
    Target[] PackDependencies => [Publish, WindowsInstaller, GayaPackage];

    Target[] ReleaseCommitDependencies => [UpdateProjectVersions];

    /// <summary>Bricks take their version from package.json rather than their project file.</summary>
    IEnumerable<Project> VersionedProjects => Solution.AllProjects.Where(project => !HasPackageManifest(project));

    const string ShaderSourceDirectoryName = "Turian/Packages/org.mass4.turian.vulkan/Source~/Turian.Engine.Vulkan";

    const string RuntimeAssembliesTarget = "CopyTurianRuntimeAssemblies";
    const string RuntimeLibraryDirectoryProperty = "TurianRuntimeLibraryDirectory";
    Project StudioProject => Solution.Editor.Turian_Editor_Studio;
    Project CliProject => Solution.Editor.Turian_Editor_CLI;
    Project BootstrapProject => Solution.Editor.Turian_Editor_Bootstrap;
    Project CodeGeneratorProject => Solution.Editor.CSharp.Turian_CSharp_CodeGenerator;
    Project RuntimeAssembliesProject => Solution.Editor.Platform.Turian_Editor_Build_Platform_Desktop;
    string CliLauncherName => CliProject.Name.Replace(".Editor.", "-", StringComparison.Ordinal).ToLowerInvariant();
    string StudioLauncherName => StudioProject.Name.Replace(".Editor.", "-", StringComparison.Ordinal).ToLowerInvariant();

    partial void ConfigurePublish(ref DotNetPublishSettings settings) =>
        settings = settings
            .SetProperty("UseAppHost", "false")
            .SetProperty("SatelliteResourceLanguages", "en")
            .SetAuthors("Bruno Massa");

    partial void OnCompiled() => CopyPlatformAssets();

    partial void OnPublished() => PublishEditorExtras();

    partial void TestInstalledProduct(AbsolutePath installDirectory) =>
        SmokeTestInstall(installDirectory / InstallDirectoryName, "setup");

    bool HasPackageManifest(Project project)
    {
        for (var directory = project.Directory; directory is not null && directory.ToString().StartsWith(RootDirectory, StringComparison.Ordinal); directory = directory.Parent)
        {
            if ((directory / "package.json").FileExists())
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Copies the platform assets next to the Studio build, where the editor looks for them.</summary>
    void CopyPlatformAssets()
    {
        var studioOutputDirectory = StudioProject.Directory / "bin" / Config / "net11.0";
        var platformSourceDirectory = CliProject.Directory / "Platform";
        var platformTargetDirectory = studioOutputDirectory / "Platform";

        Log.Information("Copying platform assets from {Source} to {Target}", platformSourceDirectory, platformTargetDirectory);

        platformSourceDirectory.CreateDirectory();
        platformTargetDirectory.DeleteDirectory();
        platformSourceDirectory.CopyToDirectory(studioOutputDirectory);
    }

    void PublishEditorExtras()
    {
        var libraryDirectory = PublishOutput(StudioProject);
        (PublishDir / "lib").DeleteDirectory();
        foreach (var file in PublishDir.GlobFiles("turian-cli", "turian-studio", "turian-cli.exe", "turian-studio.exe"))
        {
            file.DeleteFile();
        }

        foreach (var directory in Directory.EnumerateDirectories(PublishedInstallDirectory))
        {
            var name = Path.GetFileName(directory);
            if (name != Version && ReleaseTagRegex().IsMatch($"v{name}"))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        PublishedApplicationDirectory.GlobFiles("**/*.pdb", "**/*.xml").ForEach(file => file.DeleteFile());
        (CodeGeneratorProject.Directory / "bin" / Config / "netstandard2.0" / "Turian.CSharp.CodeGenerator.dll")
            .CopyToDirectory(libraryDirectory, ExistsPolicy.FileOverwrite);

        _ = DotNetMSBuild(settings => settings
            .SetTargetPath(RuntimeAssembliesProject.Path)
            .SetTargets(RuntimeAssembliesTarget)
            .SetConfiguration(Config)
            .SetRestore(true)
            .SetNodeReuse(false)
            .SetMaxCpuCount(1)
            .SetProperty("NoLocalPackages", NoLocalPackages)
            .SetProperty("RuntimeIdentifier", RuntimeIdentifier)
            .SetProperty(RuntimeLibraryDirectoryProperty, libraryDirectory));

        PublishBootstrap(CliLauncherName);
        PublishBootstrap(StudioLauncherName);
        File.WriteAllText(PublishedInstallDirectory / "current", Version + "\n");
        File.WriteAllText(PublishedInstallDirectory / "install.json", InstallMarker("zip") + "\n");

        PublishedApplicationDirectory.GlobDirectories("**/*")
            .OrderByDescending(directory => directory.ToString().Length)
            .Where(directory => !Directory.EnumerateFileSystemEntries(directory).Any())
            .ForEach(directory => directory.DeleteDirectory());
    }

    void PublishBootstrap(string launcherName)
    {
        var output = PublishedApplicationDirectory / ".bootstrap";
        output.CreateOrCleanDirectory();
        _ = DotNetPublish(settings => settings
            .SetProject(BootstrapProject)
            .SetConfiguration(Config)
            .SetOutput(output)
            .SetRuntime(RuntimeIdentifier)
            .SetSelfContained(false)
            .SetPublishSingleFile(true)
            .SetProperty("OutputType", launcherName == StudioLauncherName ? "WinExe" : "Exe")
            .SetProperty("IntermediateOutputPath", $"obj/{launcherName}/"));
        var extension = RuntimeIdentifier.StartsWith("win-", StringComparison.Ordinal) ? ".exe" : string.Empty;
        var file = $"{launcherName}{extension}";
        (output / $"{BootstrapProject.Name}{extension}").Move(PublishedApplicationDirectory / file,
            ExistsPolicy.FileOverwrite);
        (PublishedApplicationDirectory / file).Copy(PublishedInstallDirectory / file, ExistsPolicy.FileOverwrite);
        output.DeleteDirectory();
    }
}

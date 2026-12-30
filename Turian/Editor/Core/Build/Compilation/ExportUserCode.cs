using MASS4.Bricks;

namespace Turian.Editor.Core;

/// <summary>
/// Publishes the user project as a standalone executable and packages assets. A build profile chooses the target,
/// platform, configuration and script symbols. The exported folder is named after the game. With a deployment, the
/// finished build is then installed on a device and started.
/// </summary>
public sealed partial class ExportUserCode(
    IAppSettings settings,
    ILogger logger,
    BuildConfiguration configuration = BuildConfiguration.Release,
    ProjectBuildProfile? profile = null,
    string? outputDirectory = null,
    BuildDeployment? deployment = null)
    : CompilerBase(settings, logger), IUserCodeCompiler
{
    readonly ProjectBuildProfile? profile = deployment?.Development == true && profile is not null
        ? profile with { Profile = profile.Profile.ForDevelopment() }
        : profile;

    /// <inheritdoc />
    protected override ProjectSettingsCollection? SettingsOverrides => profile?.Profile;

    /// <summary>Where the build was installed, after an export with a deployment; otherwise null.</summary>
    public DeployedBuild? Deployed { get; private set; }

    /// <summary>The destination folder containing the executable and its content.</summary>
    internal string OutputDirectory => outputDirectory ?? ExportOutputDir(Settings.ProjectAbsoluteDir,
        Path.Combine("Output", Settings.TitleToPathFriendly ?? "Game"));

    /// <summary>Checks effective profile settings and platform tools before expensive build work starts.</summary>
    public void Validate()
    {
        ProjectSettingsLoader.LoadFromSources(Settings, SettingsOverrides);
        var platform = BuildPlatforms.For(profile?.Profile);
        if (deployment is not null && !platform.Deploys)
        {
            throw new InvalidOperationException(
                $"{platform.DisplayName} runs on this computer. Select a device platform in Build Profiles to deploy.");
        }
        var context = Context(string.Empty);
        if (platform.ValidateExport(context) is { } invalid)
        {
            throw new InvalidOperationException(invalid);
        }

        if (platform.CheckToolchain() is { IsReady: false } status)
        {
            throw new InvalidOperationException(status.Message);
        }
    }

    /// <inheritdoc />
    public Task<string> ExecuteAsync() => ExecuteAsync(CancellationToken.None);

    /// <summary>Publishes the project and returns the export output directory.</summary>
    /// <param name="cancellationToken">Stops the export and the build processes it started.</param>
    /// <param name="step">Receives the name of each step that can take long, as it starts.</param>
    public async Task<string> ExecuteAsync(CancellationToken cancellationToken, Action<string>? step = null)
    {
        Validate();
        var csprojFilePath = await SetupAsync(GenerateCsProjFile, cancellationToken).ConfigureAwait(false);
        EnsureDirectory(csprojFilePath);
        if (profile?.Profile is { NativeAot: true } nativeProfile)
        {
            await ExportRuntimeGenerator.GenerateAsync(csprojFilePath, Settings, nativeProfile, Logger,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var exportOutputPath = OutputDirectory;
        Logger.LogInformation("Export output path: {Path}", exportOutputPath);
        EnsureDirectory(exportOutputPath + Path.DirectorySeparatorChar);
        if (RunsHeadlessByAccident(Settings.ProjectAbsoluteDir, profile?.Profile))
        {
            Logger.LogWarning(
                "No render brick is installed, so this client build runs headless. Add {Brick} to play it in a window",
                ProjectPackages.RenderBrick);
        }

        var platform = BuildPlatforms.For(profile?.Profile);
        var context = Context(csprojFilePath) with { Cancellation = cancellationToken };

        step?.Invoke(L("Packing the assets"));
        await platform.PrepareAsync(context, cancellationToken).ConfigureAwait(false);

        // SetupAsync already restored this project, so skip the implicit restore of `dotnet publish`.
        var startInfo = new ProcessStartInfo(DotnetLocator.Find())
        {
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(context.ProjectFile)),
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in platform.PublishArguments(context))
        {
            startInfo.ArgumentList.Add(argument);
        }
        startInfo.ArgumentList.Add(PathMapArgument(Settings.ProjectAbsoluteDir,
            ProjectPackages.ResolveOrEmpty(Settings.ProjectAbsoluteDir)));

        WithoutLocatorEnvironment(startInfo);

        step?.Invoke(L("Building the game"));
        var (exitCode, output, error) = await RunAsync(startInfo, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            Logger.LogError("Export failed: {Output}\n{Error}", output, error);
            throw new InvalidOperationException(FailureMessage(output));
        }

        if (profile?.Profile is { NativeAot: true })
        {
            Logger.LogInformation("NativeAOT publish: {Output}\n{Error}", output, error);
        }

        var artifact = await platform.FinalizeAsync(context, cancellationToken).ConfigureAwait(false);

        Logger.LogInformation("Export succeeded");
        if (deployment is not null)
        {
            step?.Invoke(L("Installing on the device"));
            // The wait ends at once: a platform can sit in a device tool that does not take the token.
            var device = await platform.DeployAsync(context, artifact, deployment.Device, cancellationToken)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            Deployed = new DeployedBuild(platform, context, device);
        }

        return artifact.OutputDirectory;
    }

    // ── Private helpers ────────────────────────────────────────────────────────

    BuildPlatformContext Context(string projectFile) => new(Settings, Logger, projectFile, OutputDirectory,
        (profile?.Profile.Configuration ?? configuration).ToString(), profile?.Profile);

    string GenerateCsProjFile()
    {
        var project = CsProjectGenerator.GenerateExecutable(Settings, Logger, ExecutableGenerationMode.Export,
            profile?.Profile);
        GeneratedProject.Save(project);
        if (ContentKey.PassphraseFor(Settings, profile?.Profile) is { } passphrase)
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(project.FullPath)!, ContentKey.SourceFileName),
                ContentKey.Source(passphrase));
        }

        return project.FullPath;
    }

    /// <summary>
    /// Replaces this machine's folders in what the compiler writes: every <c>[CallerFilePath]</c>, which UI code uses
    /// for control identities, would otherwise put the full path of its source file inside the game.
    /// </summary>
    /// <param name="projectRoot">The project's folder.</param>
    /// <param name="bricks">The project's bricks, which can be anywhere on the machine.</param>
    /// <returns>The <c>dotnet publish</c> argument.</returns>
    internal static string PathMapArgument(string projectRoot, IEnumerable<ResolvedPackage> bricks)
    {
        // The first folder that contains a file wins, so the most specific ones come first.
        IEnumerable<(string From, string To)> folders =
        [
            .. bricks.Select(static brick => (brick.RootPath, "/_/Bricks/" + brick.Id)),
            (projectRoot, "/_"),
            (CsProjectGenerator.TurianDir(), "/_/Turian"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "/_/Home"),
        ];
        // The compiler names files by the folder behind a link, but keeps the link in paths given to it in full.
        // It splits the list at commas and equals signs, which it reads as text when doubled.
        var map = string.Join(',', folders.Where(static folder => folder.From.Length > 0)
            .SelectMany(static folder => new[] { Path.GetFullPath(folder.From), BehindLinks(folder.From) }.Distinct()
                .Select(from => $"{from.Replace(",", ",,").Replace("=", "==")}={folder.To}")));
        return "-p:PathMap=" + Microsoft.Build.Evaluation.ProjectCollection.Escape(map).Replace(",", "%2C");
    }

    // .NET resolves a link only when it is the last part of the path.
    static string BehindLinks(string folder)
    {
        var full = Path.GetFullPath(folder);
        var real = Path.GetPathRoot(full)!;
        foreach (var part in full[real.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            real = Path.Combine(real, part);
            real = Directory.ResolveLinkTarget(real, returnFinalTarget: true)?.FullName ?? real;
        }

        return real;
    }

    /// <summary>The failure shown to the user: the first build errors, or the bare fact when the build named none.</summary>
    /// <param name="output">What <c>dotnet publish</c> wrote.</param>
    /// <returns>The message.</returns>
    internal static string FailureMessage(string output)
    {
        // MSBuild writes "origin: error CODE: text [project]", and repeats each error in its summary.
        var errors = output.Split('\n').Select(static line => BuildError().Match(line)).Where(static match => match.Success)
            .Select(static match => match.Groups["code"].Value + match.Groups["text"].Value).Distinct().Take(3).ToList();
        return errors.Count == 0 ? "Export failed." : "Export failed: " + string.Join(Environment.NewLine, errors);
    }

    [GeneratedRegex(@"(^|:)\s*error\s*((?<code>[A-Z]+\d+:)|:\s*)(?<text>.+?)(\s\[[^\]]*\])?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex BuildError();

    /// <summary>A client build without a render brick opens no window: the game runs the headless player.</summary>
    internal static bool RunsHeadlessByAccident(string projectRoot, BuildProfile? profile) =>
        (profile?.Target ?? BuildTarget.Client) == BuildTarget.Client
        && !BuildProfiles.HasPlayer(BuildProfiles.ShippingBricks(ProjectPackages.ResolveOrEmpty(projectRoot),
            BuildTarget.Client));
}

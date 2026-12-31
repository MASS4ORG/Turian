using NuGet.Versioning;

namespace Build;

sealed partial class Build
{
    [Parameter("Update channel: stable or beta (default: stable)")]
    readonly string Channel = "stable";

    [Parameter("Minimum compatible version (default: two reachable releases back)")]
    readonly string MinVersion;

    [Parameter("Portable archive RIDs expected for this release")]
    readonly string[] UpdateRids = ["linux-x64", "win-x64"];

    [Parameter("Override the release notes URL")]
    readonly string UpdateReleaseNotesUrl;

    [Parameter("Require a release signing key when generating the manifest")]
    readonly bool RequireUpdateSignature;

    [Parameter("Resume publication of the same release bytes after a failed upload")]
    readonly bool ResumeUpdateRelease;

    [Parameter("Manifest to verify locally (default: the selected channel's dist manifest)")]
    readonly AbsolutePath UpdateManifestFile;

    string ManifestPath => UpdateManifestFile ?? ArtifactsDirectory / $"{Channel}.json";

    /// <summary>Routes GitHub releases through the signed draft workflow for this project.</summary>
    protected override void OnTargetRunning(string target)
    {
        if (target == nameof(GitHubCreateRelease))
        {
            throw new InvalidOperationException("Use PublishUpdateRelease to publish a verified Turian release.");
        }

        base.OnTargetRunning(target);
    }

    /// <summary>Builds and optionally signs the channel manifest from the packaged portable archives.</summary>
    public Target PublishUpdateManifest => td => td.Executes(() =>
    {
        var releasedAt = DateTimeOffset.Parse(Git("log -1 --format=%cI", logOutput: false).Single().Text,
            CultureInfo.InvariantCulture);
        var manifest = UpdateManifest.Create(Channel, Version, releasedAt, MinVersion ?? DefaultMinVersion(),
            UpdateReleaseNotesUrl ?? $"https://github.com/{GithubRepository}/releases/tag/{TagName}",
            new Uri($"https://github.com/{GithubRepository}/releases/download/{TagName}/"),
            ArtifactsDirectory, ProductName, UpdateRids);
        var privateKey = Environment.GetEnvironmentVariable(UpdateSigning.PrivateKeyVariable);
        if (RequireUpdateSignature && string.IsNullOrWhiteSpace(privateKey))
        {
            throw new InvalidOperationException($"Set {UpdateSigning.PrivateKeyVariable} to sign the release.");
        }

        ArtifactsDirectory.CreateDirectory();
        File.Delete(ManifestPath + ".sig");
        manifest.Write(ManifestPath);
        if (!string.IsNullOrWhiteSpace(privateKey))
        {
            UpdateSigning.Sign(ManifestPath, ManifestPath + ".sig", privateKey, ReadUpdatePublicKey());
        }
    });

    /// <summary>Verifies a downloaded manifest and its detached signature against the release public key.</summary>
    public Target VerifyUpdateManifest => td => td.Executes(() =>
        UpdateSigning.Verify(ManifestPath, ManifestPath + ".sig", ReadUpdatePublicKey()));

    /// <summary>Publishes the GitHub release after verifying its draft assets.</summary>
    public Target PublishUpdateRelease => td => td
        .Requires(() => GithubToken)
        .Executes(async () =>
        {
            var tags = Git("tag --points-at HEAD", logOutput: false);
            if (!tags.Any(tag => tag.Text == TagName))
            {
                throw new InvalidOperationException($"Check out {TagName} before publishing its release.");
            }

            UpdateSigning.Verify(ManifestPath, ManifestPath + ".sig", ReadUpdatePublicKey());
            var manifest = UpdateManifest.Read(ManifestPath);
            if (manifest.Channel != Channel || manifest.Version != Version)
            {
                throw new InvalidOperationException("The signed manifest must match the selected channel and version.");
            }

            var packages = ArtifactsDirectory.GlobFiles($"{ProductName}-{Version}-*.zip", $"Gaya-{Version}-*.zip",
                $"{ProductName}-{Version}-*.exe", $"*_{Version}_*.deb");
            foreach (var installer in RequiredReleaseInstallers(manifest.Artifacts.Keys))
            {
                if (!installer.FileExists())
                {
                    throw new FileNotFoundException($"The release is missing {installer.Name}.", installer);
                }
            }

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            var store = new GitHubUpdateStore(http, GithubRepository, GithubToken);
            await store.VerifyTag(TagName, Git("rev-parse HEAD", logOutput: false).Single().Text);
            await UpdateReleasePublisher.Publish(store, manifest, ManifestPath, packages.Select(path => path.ToString()),
                ReadChangelogSection(TagName), ResumeUpdateRelease);
        });

    IEnumerable<AbsolutePath> RequiredReleaseInstallers(IEnumerable<string> rids)
    {
        foreach (var rid in rids)
        {
            yield return ArtifactsDirectory / $"Gaya-{Version}-{rid}.zip";
            if (rid == "win-x64")
            {
                yield return WindowsInstallerFile;
            }

            if (DebianArchitectures.TryGetValue(rid, out var architecture))
            {
                yield return DebianArchive("turian-common", architecture);
                yield return DebianArchive(CliLauncherName, architecture);
                yield return DebianArchive(StudioLauncherName, architecture);
            }
        }
    }

    string DefaultMinVersion()
    {
        var release = SemanticVersion.Parse(Version);
        var prior = Git("tag --merged HEAD", logOutput: false)
            .Select(static output => output.Text)
            .Where(static tag => ReleaseTagRegex().IsMatch(tag))
            .Select(static tag => SemanticVersion.Parse(tag[1..]))
            .Where(candidate => VersionComparer.VersionRelease.Compare(candidate, release) < 0)
            .OrderDescending(VersionComparer.VersionRelease)
            .Take(2)
            .ToArray();
        return prior.LastOrDefault()?.ToNormalizedString() ?? "0.0.0";
    }

    static string ReadUpdatePublicKey()
    {
        var key = File.ReadAllText(RootDirectory / "Gaya" / "Gaya.Host" / "Resources" / "update-public-key.txt").Trim();
        var configured = Environment.GetEnvironmentVariable(UpdateSigning.PublicKeyVariable);
        if (!string.IsNullOrWhiteSpace(configured) && configured.Trim() != key)
        {
            throw new InvalidOperationException($"{UpdateSigning.PublicKeyVariable} differs from the Gaya host key.");
        }

        return key;
    }
}

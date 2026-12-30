using System.Threading.Tasks;
using NuGet.Versioning;

namespace Build;

/// <summary>Stages release assets on a private draft until the release is ready to publish.</summary>
interface IUpdateReleaseStore
{
    /// <summary>Finds a published release or draft for the requested tag.</summary>
    Task<StagedRelease> Find(string tag);

    /// <summary>Gets the current stable release, if any.</summary>
    Task<StagedRelease> Latest();

    /// <summary>Creates an unpublished release for an existing tag.</summary>
    Task<StagedRelease> CreateDraft(string tag, string notes, bool prerelease);

    /// <summary>Attaches an asset to a draft.</summary>
    Task<StagedAsset> Upload(long releaseId, string name, string source);

    /// <summary>Downloads the actual stored bytes of an asset.</summary>
    Task Download(long assetId, string destination);

    /// <summary>Removes a failed upload from a release that is still a draft.</summary>
    Task RemoveDraftAsset(long releaseId, long assetId);

    /// <summary>Makes the release visible and advances the stable pointer for a stable release.</summary>
    Task PublishDraft(long releaseId, bool prerelease);
}

/// <summary>A draft or published GitHub release and its attached assets.</summary>
sealed record StagedRelease(long Id, string Tag, bool Draft, bool Prerelease, IReadOnlyList<StagedAsset> Assets);

/// <summary>A named asset attached to a release.</summary>
sealed record StagedAsset(long Id, string Name, string State);

/// <summary>Verifies draft assets before making a release visible.</summary>
static class UpdateReleasePublisher
{
    internal static async Task Publish(IUpdateReleaseStore store, UpdateManifest manifest, string manifestFile,
        IEnumerable<string> packages, string notes, bool resume)
    {
        var tag = $"v{manifest.Version}";
        var prerelease = manifest.Channel == "beta";
        var channelFile = $"{manifest.Channel}.json";
        var scratch = Directory.CreateTempSubdirectory("gaya-update-publish-");
        try
        {
            var files = packages.ToDictionary(static path => Path.GetFileName(path), StringComparer.Ordinal);
            var updateArchives = manifest.Artifacts.Values.ToDictionary(
                static artifact => Uri.UnescapeDataString(new Uri(artifact.Url).Segments[^1]), StringComparer.Ordinal);
            foreach (var (name, artifact) in updateArchives)
            {
                using var stream = File.OpenRead(files[name]);
                if (stream.Length != artifact.Size || UpdateManifest.Digest(stream) != artifact.Sha256)
                {
                    throw new IOException($"Archive does not match the signed manifest: {name}");
                }

                var checksum = Path.Combine(scratch.FullName, name + ".sha256");
                File.WriteAllText(checksum, $"{artifact.Sha256}  {name}\n");
                files.Add(Path.GetFileName(checksum), checksum);
            }

            files.Add(channelFile, manifestFile);
            files.Add(channelFile + ".sig", manifestFile + ".sig");
            var release = await store.Find(tag);
            if (release is not null && (!resume || release.Prerelease != prerelease))
            {
                throw new InvalidOperationException($"A release already exists for {tag}.");
            }

            var download = Path.Combine(scratch.FullName, "download");
            if (!prerelease && (release is null || release.Draft))
            {
                await CheckStableVersion(store, manifest, download);
            }

            release ??= await store.CreateDraft(tag, notes, prerelease);
            if (release.Assets.Any(asset => !files.ContainsKey(asset.Name)))
            {
                throw new InvalidOperationException($"The release for {tag} has assets outside the requested release.");
            }

            var assets = release.Assets.ToDictionary(static asset => asset.Name, StringComparer.Ordinal);
            // Store the signed identity on the draft before its payload so retries must use the same manifest.
            await VerifyOrUpload(channelFile + ".sig", files[channelFile + ".sig"]);
            await VerifyOrUpload(channelFile, files[channelFile]);
            foreach (var (name, source) in files.Where(file => file.Key != channelFile && file.Key != channelFile + ".sig"))
            {
                await VerifyOrUpload(name, source);
            }

            if (release.Draft)
            {
                if (!prerelease)
                {
                    await CheckStableVersion(store, manifest, download);
                }

                await store.PublishDraft(release.Id, prerelease);
            }

            async Task VerifyOrUpload(string name, string source)
            {
                var asset = assets.GetValueOrDefault(name);
                if (release.Draft && asset is { State: "starter" })
                {
                    await store.RemoveDraftAsset(release.Id, asset.Id);
                    asset = null;
                }

                var repair = resume && release.Draft && asset is not null &&
                    (updateArchives.ContainsKey(name) || (name.EndsWith(".sha256", StringComparison.Ordinal) &&
                        updateArchives.ContainsKey(name[..^".sha256".Length])));
                if (asset is null)
                {
                    if (!release.Draft)
                    {
                        throw new InvalidOperationException($"Published release {tag} is missing {name}.");
                    }

                    asset = await store.Upload(release.Id, name, source);
                }

                var updateArchive = updateArchives.GetValueOrDefault(name);
                using var expected = File.OpenRead(source);
                var expectedSize = updateArchive?.Size ?? expected.Length;
                var expectedHash = updateArchive?.Sha256 ?? UpdateManifest.Digest(expected);
                if (await Matches(asset.Id))
                {
                    return;
                }

                if (repair)
                {
                    await store.RemoveDraftAsset(release.Id, asset.Id);
                    asset = await store.Upload(release.Id, name, source);
                    if (await Matches(asset.Id))
                    {
                        return;
                    }
                }

                throw new IOException($"GitHub asset {name} differs from the local file.");

                async Task<bool> Matches(long assetId)
                {
                    await store.Download(assetId, download);
                    using var actual = File.OpenRead(download);
                    return actual.Length == expectedSize && UpdateManifest.Digest(actual) == expectedHash;
                }
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    static async Task CheckStableVersion(IUpdateReleaseStore store, UpdateManifest manifest, string download)
    {
        var latest = await store.Latest();
        if (latest is null)
        {
            return;
        }

        var latestVersion = SemanticVersion.Parse(latest.Tag.TrimStart('v'));
        if (VersionComparer.VersionRelease.Compare(SemanticVersion.Parse(manifest.Version), latestVersion) <= 0)
        {
            throw new InvalidOperationException("The stable release version must increase.");
        }

        var previous = latest.Assets.SingleOrDefault(static asset => asset.Name == "stable.json");
        if (previous is not null)
        {
            await store.Download(previous.Id, download);
            var previousVersion = SemanticVersion.Parse(UpdateManifest.Read(download).MinVersion);
            if (VersionComparer.VersionRelease.Compare(SemanticVersion.Parse(manifest.MinVersion), previousVersion) < 0)
            {
                throw new InvalidOperationException("The stable compatibility floor cannot decrease.");
            }
        }
    }
}

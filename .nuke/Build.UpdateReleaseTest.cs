using System.Threading.Tasks;

namespace Build;

sealed partial class Build
{
    /// <summary>Checks the update wire contract and exercises signing and publication without a remote store.</summary>
    public Target TestUpdateRelease => td => td.Executes(async () =>
    {
        var scratch = Directory.CreateTempSubdirectory("gaya-update-test-");
        try
        {
            var directory = scratch.FullName;
            var privateKey = Path.Combine(directory, "private.der");
            var publicKey = Path.Combine(directory, "public.der");
            Check(UpdateSigning.Run("openssl", "genpkey", "-algorithm", "ED25519", "-outform", "DER", "-out",
                privateKey).ExitCode == 0, "Could not generate a temporary Ed25519 key.");
            Check(UpdateSigning.Run("openssl", "pkey", "-inform", "DER", "-in", privateKey, "-pubout", "-outform",
                "DER", "-out", publicKey).ExitCode == 0, "Could not export the temporary public key.");
            var secret = Convert.ToBase64String(File.ReadAllBytes(privateKey));
            var trust = Convert.ToBase64String(File.ReadAllBytes(publicKey));
            var store = new DryRunUpdateStore();
            var (oldRelease, oldPath) = Prepare("5.19.0");
            var fixture = File.ReadAllText(BuildProjectDirectory / "fixtures" / "update-manifest-v1.json");
            Check(fixture.ReplaceLineEndings("\n") == File.ReadAllText(oldPath), "Update manifest v1 differs from its fixture.");
            var tampered = Path.Combine(directory, "tampered.json");
            var changed = File.ReadAllBytes(oldPath);
            changed[^2] ^= 1;
            File.WriteAllBytes(tampered, changed);
            await ExpectFailure<InvalidOperationException>(() =>
            {
                UpdateSigning.Verify(tampered, oldPath + ".sig", trust);
                return Task.CompletedTask;
            });

            await Publish(oldRelease, oldPath, resume: false);
            var (lowerFloor, lowerFloorPath) = Prepare("5.20.0", minVersion: "5.17.0");
            await ExpectFailure<InvalidOperationException>(() => Publish(lowerFloor, lowerFloorPath, resume: false));
            Check(await store.Find("v5.20.0") is null, "A rejected compatibility floor left a draft behind.");

            var (newRelease, newPath) = Prepare("5.20.0");
            var installer = Path.Combine(directory, $"{ProductName}-5.20.0-win-x64-setup.exe");
            File.WriteAllText(installer, "first installer");
            store.CorruptUpload = "Turian-5.20.0-linux-x64.zip";
            await ExpectFailure<IOException>(() => Publish(newRelease, newPath, resume: false));
            Check((await store.Find("v5.20.0")).Draft && (await store.Latest()).Tag == "v5.19.0",
                "Failed verification changed the stable release or exposed the draft.");
            store.CorruptUpload = null;
            await ExpectFailure<InvalidOperationException>(() => Publish(newRelease, newPath, resume: false));
            var changedManifest = newRelease with { MinVersion = "5.19.0" };
            var changedPath = Path.Combine(directory, "changed-retry.json");
            changedManifest.Write(changedPath);
            UpdateSigning.Sign(changedPath, changedPath + ".sig", secret, trust);
            await ExpectFailure<IOException>(() => Publish(changedManifest, changedPath, resume: true));
            Check(store.RemovedAssets == 0, "Retry changed the draft's signed identity.");
            await Publish(newRelease, newPath, resume: true);
            Check((await store.Latest()).Tag == "v5.20.0", "The verified release did not reach the stable channel.");
            Check(store.RemovedAssets == 1, "Retry did not replace the corrupt asset exactly once.");

            await ExpectFailure<InvalidOperationException>(() => Publish(newRelease, newPath, resume: false));
            File.WriteAllText(installer, "changed installer");
            await ExpectFailure<IOException>(() => Publish(newRelease, newPath, resume: true));
            File.WriteAllText(installer, "first installer");
            await Publish(newRelease, newPath, resume: true);

            await Publish(oldRelease, oldPath, resume: true);
            Check((await store.Latest()).Tag == "v5.20.0", "Retrying a published release rolled back the channel.");

            var (staleRelease, stalePath) = Prepare("5.18.0");
            await ExpectFailure<InvalidOperationException>(() => Publish(staleRelease, stalePath, resume: false));
            Check(await store.Find("v5.18.0") is null, "A rejected stable version left a draft behind.");
            var (betaRelease, betaPath) = Prepare("5.21.0", "beta");
            store.FailedUpload = "Turian-5.21.0-win-x64.zip";
            await ExpectFailure<IOException>(() => Publish(betaRelease, betaPath, resume: false));
            store.FailedUpload = null;
            await Publish(betaRelease, betaPath, resume: true);
            Check(store.RemovedAssets == 2, "Retry did not remove the failed upload placeholder.");
            Check((await store.Latest()).Tag == "v5.20.0" && !(await store.Find("v5.21.0")).Draft,
                "The beta release must be published without replacing stable.");

            File.Delete(Path.Combine(directory, "Turian-5.20.0-win-x64.zip"));
            await ExpectFailure<FileNotFoundException>(() =>
            {
                MakeManifest("5.20.0", directory, "stable");
                return Task.CompletedTask;
            });

            Task Publish(UpdateManifest manifest, string path, bool resume) => UpdateReleasePublisher.Publish(store,
                manifest, path, Directory.EnumerateFiles(directory, $"{ProductName}-{manifest.Version}-*"), "Notes", resume);

            (UpdateManifest Manifest, string Path) Prepare(string version, string channel = "stable", string minVersion = "5.18.0")
            {
                foreach (var rid in FixtureRids)
                {
                    File.WriteAllText(Path.Combine(directory, $"{ProductName}-{version}-{rid}.zip"), "abc");
                }

                var manifest = MakeManifest(version, directory, channel, minVersion);
                var path = Path.Combine(directory, $"{version}.json");
                manifest.Write(path);
                UpdateSigning.Sign(path, path + ".sig", secret, trust);
                return (manifest, path);
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    });

    static readonly string[] FixtureRids = ["linux-x64", "osx-x64", "win-x64"];

    static UpdateManifest MakeManifest(string version, string directory, string channel, string minVersion = "5.18.0") =>
        UpdateManifest.Create(channel, version, new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero), minVersion,
            $"https://github.com/example/turian/releases/tag/v{version}",
            new Uri($"https://github.com/example/turian/releases/download/v{version}/"), directory, ProductName, FixtureRids);

    static async Task ExpectFailure<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    sealed class DryRunUpdateStore : IUpdateReleaseStore
    {
        readonly Dictionary<long, StagedRelease> releases = new();
        readonly Dictionary<long, byte[]> assets = new();
        StagedRelease latest;
        long nextAssetId;

        internal string CorruptUpload { get; set; }
        internal string FailedUpload { get; set; }
        internal int RemovedAssets { get; private set; }

        /// <inheritdoc />
        public Task<StagedRelease> Find(string tag) => Task.FromResult(releases.Values.SingleOrDefault(release => release.Tag == tag));

        /// <inheritdoc />
        public Task<StagedRelease> Latest() => Task.FromResult(latest);

        /// <inheritdoc />
        public Task<StagedRelease> CreateDraft(string tag, string notes, bool prerelease)
        {
            var release = new StagedRelease(releases.Count + 1, tag, true, prerelease, []);
            releases.Add(release.Id, release);
            return Task.FromResult(release);
        }

        /// <inheritdoc />
        public Task<StagedAsset> Upload(long releaseId, string name, string source)
        {
            var release = releases[releaseId];
            Check(release.Draft && release.Assets.All(asset => asset.Name != name), "Cannot modify release assets.");
            var failed = name == FailedUpload;
            var asset = new StagedAsset(++nextAssetId, name, failed ? "starter" : "uploaded");
            assets.Add(asset.Id, failed || name == CorruptUpload ? [0] : File.ReadAllBytes(source));
            releases[releaseId] = release with { Assets = [.. release.Assets, asset] };
            if (failed)
            {
                throw new IOException("Upload left a starter asset.");
            }

            return Task.FromResult(asset);
        }

        /// <inheritdoc />
        public Task Download(long assetId, string destination)
        {
            File.WriteAllBytes(destination, assets[assetId]);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task RemoveDraftAsset(long releaseId, long assetId)
        {
            var release = releases[releaseId];
            Check(release.Draft && release.Assets.Any(asset => asset.Id == assetId), "Cannot remove a published asset.");
            releases[releaseId] = release with { Assets = release.Assets.Where(asset => asset.Id != assetId).ToArray() };
            assets.Remove(assetId);
            RemovedAssets++;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task PublishDraft(long releaseId, bool prerelease)
        {
            var release = releases[releaseId] with { Draft = false };
            releases[releaseId] = release;
            if (!prerelease)
            {
                latest = release;
            }

            return Task.CompletedTask;
        }
    }
}

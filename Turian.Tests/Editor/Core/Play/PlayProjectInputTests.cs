namespace Turian.Tests.Editor.Core.Play;

/// <summary>Checks that each worker receives a disposable copy of the project inputs.</summary>
public class PlayProjectInputTests
{
    /// <summary>Copies source inputs without sharing mutable files or stale build output.</summary>
    [Fact]
    public void PrepareCopiesProjectInputsWithoutBuildOutputAndOwnsItsSnapshot()
    {
        var source = Directory.CreateTempSubdirectory("turian-play-input-source-");
        try
        {
            Directory.CreateDirectory(Path.Combine(source.FullName, "Assets"));
            Directory.CreateDirectory(Path.Combine(source.FullName, "Bricks", "embedded", "bin"));
            Directory.CreateDirectory(Path.Combine(source.FullName, "Bricks", "embedded", ".git"));
            Directory.CreateDirectory(Path.Combine(source.FullName, ".Cache", "Assets"));
            File.WriteAllText(Path.Combine(source.FullName, "Assets", "code.cs"), "original");
            new ProjectManifest
            {
                Dependencies = { ["user.test.registry"] = "1.2.3" },
            }.Save(source.FullName);
            const string packageLock = "{\"dependencies\":{}}";
            File.WriteAllText(Path.Combine(source.FullName, "Bricks", "packages-lock.json"), packageLock);
            File.WriteAllText(Path.Combine(source.FullName, "Bricks", "embedded", "source.cs"), "source");
            File.WriteAllText(Path.Combine(source.FullName, "Bricks", "embedded", "bin", "old.dll"), "output");
            File.WriteAllText(Path.Combine(source.FullName, "Bricks", "embedded", ".git", "config"), "private remote");
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(Path.Combine(source.FullName, "Bricks", "embedded", "back"),
                    Path.Combine(source.FullName, "Bricks"));
            }
            File.WriteAllText(Path.Combine(source.FullName, ".Cache", "Assets", "old.bin"), "cache");
            const string targets = "<Project><Target Name=\"PolisBuildSettings\" /></Project>";
            File.WriteAllText(Path.Combine(source.FullName, "Directory.Build.targets"), targets);
            const string nugetConfig = "<configuration><packageSourceCredentials><private>secret</private></packageSourceCredentials></configuration>";
            File.WriteAllText(Path.Combine(source.FullName, "NuGet.Config"), nugetConfig);

            using var snapshot = PlayProjectInput.Prepare(new BuildAppSettings { ProjectAbsoluteDir = source.FullName });

            Assert.NotEqual(source.FullName, snapshot.ProjectPath);
            Assert.Equal("original", File.ReadAllText(Path.Combine(snapshot.ProjectPath, "Assets", "code.cs")));
            Assert.Equal("1.2.3", ProjectManifest.Load(snapshot.ProjectPath).Manifest.Dependencies["user.test.registry"]);
            Assert.Equal(packageLock, File.ReadAllText(Path.Combine(snapshot.ProjectPath, "Bricks", "packages-lock.json")));
            Assert.Equal("source", File.ReadAllText(Path.Combine(snapshot.ProjectPath, "Bricks", "embedded", "source.cs")));
            Assert.False(File.Exists(Path.Combine(snapshot.ProjectPath, "Bricks", "embedded", "bin", "old.dll")));
            Assert.False(Directory.Exists(Path.Combine(snapshot.ProjectPath, "Bricks", "embedded", ".git")));
            Assert.False(Directory.Exists(Path.Combine(snapshot.ProjectPath, "Bricks", "embedded", "back")));
            Assert.False(Directory.Exists(Path.Combine(snapshot.ProjectPath, ".Cache")));
            Assert.Equal(targets, File.ReadAllText(Path.Combine(snapshot.ProjectPath, "Directory.Build.targets")));
            Assert.Equal(nugetConfig, File.ReadAllText(Path.Combine(snapshot.ProjectPath, "NuGet.Config")));
            File.WriteAllText(Path.Combine(source.FullName, "Assets", "code.cs"), "changed");
            Assert.Equal("original", File.ReadAllText(Path.Combine(snapshot.ProjectPath, "Assets", "code.cs")));
            var snapshotPath = snapshot.ProjectPath;
            snapshot.Dispose();
            Assert.True(Directory.Exists(snapshotPath));
        }
        finally
        {
            source.Delete(recursive: true);
        }
    }

    /// <summary>A later session syncs changed, new and deleted inputs and keeps the mirror's build caches.</summary>
    [Fact]
    public void PrepareResyncsChangedInputsAndKeepsBuildCaches()
    {
        var source = Directory.CreateTempSubdirectory("turian-play-input-resync-");
        try
        {
            Directory.CreateDirectory(Path.Combine(source.FullName, "Assets"));
            File.WriteAllText(Path.Combine(source.FullName, "Assets", "kept.cs"), "first");
            File.WriteAllText(Path.Combine(source.FullName, "Assets", "removed.cs"), "gone");
            var settings = new BuildAppSettings { ProjectAbsoluteDir = source.FullName };

            var first = PlayProjectInput.Prepare(settings);
            var mirror = first.ProjectPath;
            Assert.Equal(Path.Combine(source.FullName, ".Cache", "play-input"), mirror);
            Directory.CreateDirectory(Path.Combine(mirror, ".Cache", "Assets"));
            File.WriteAllText(Path.Combine(mirror, ".Cache", "Assets", "import.bin"), "cache");
            Directory.CreateDirectory(Path.Combine(mirror, "Assets", "bin"));
            File.WriteAllText(Path.Combine(mirror, "Assets", "bin", "out.dll"), "build output");
            first.Dispose();

            File.WriteAllText(Path.Combine(source.FullName, "Assets", "kept.cs"), "second version");
            File.Delete(Path.Combine(source.FullName, "Assets", "removed.cs"));
            File.WriteAllText(Path.Combine(source.FullName, "Assets", "added.cs"), "new");

            using var second = PlayProjectInput.Prepare(settings);

            Assert.Equal("second version", File.ReadAllText(Path.Combine(mirror, "Assets", "kept.cs")));
            Assert.Equal("new", File.ReadAllText(Path.Combine(mirror, "Assets", "added.cs")));
            Assert.False(File.Exists(Path.Combine(mirror, "Assets", "removed.cs")));
            Assert.Equal("cache", File.ReadAllText(Path.Combine(mirror, ".Cache", "Assets", "import.bin")));
            Assert.Equal("build output", File.ReadAllText(Path.Combine(mirror, "Assets", "bin", "out.dll")));
        }
        finally
        {
            source.Delete(recursive: true);
        }
    }

    /// <summary>During Play, saved assets reach the mirror while an open one stays readable and none is removed.</summary>
    [Fact]
    public void SyncAssetsCopiesSavedAssetsWithoutDisturbingTheWorker()
    {
        var source = Directory.CreateTempSubdirectory("turian-play-input-live-");
        try
        {
            var assets = Directory.CreateDirectory(Path.Combine(source.FullName, "Assets")).FullName;
            File.WriteAllText(Path.Combine(assets, "land.bake"), "first");
            File.WriteAllText(Path.Combine(assets, "removed.png"), "still used");
            using var input = PlayProjectInput.Prepare(new BuildAppSettings { ProjectAbsoluteDir = source.FullName });
            var started = input.Fingerprint;
            var mirror = Path.Combine(input.ProjectPath, "Assets");
            using var open = new StreamReader(new FileStream(Path.Combine(mirror, "land.bake"), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete));

            File.WriteAllText(Path.Combine(assets, "land.bake"), "second version");
            File.Delete(Path.Combine(assets, "removed.png"));
            input.SyncAssets();

            Assert.Equal("second version", File.ReadAllText(Path.Combine(mirror, "land.bake")));
            Assert.Equal("first", open.ReadToEnd());
            // A lost write time would copy the file again on every sync.
            Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(assets, "land.bake")),
                File.GetLastWriteTimeUtc(Path.Combine(mirror, "land.bake")));
            Assert.True(File.Exists(Path.Combine(mirror, "removed.png")));
            Assert.Equal(started, input.Fingerprint);
            Assert.NotEqual(started, input.Sync());
            Assert.False(File.Exists(Path.Combine(mirror, "removed.png")));
        }
        finally
        {
            source.Delete(recursive: true);
        }
    }

    /// <summary>The fingerprint moves only with source changes, never with files written into the mirror.</summary>
    [Fact]
    public void FingerprintChangesOnlyWithSourceInputs()
    {
        var source = Directory.CreateTempSubdirectory("turian-play-input-fingerprint-");
        try
        {
            Directory.CreateDirectory(Path.Combine(source.FullName, "Assets"));
            var asset = Path.Combine(source.FullName, "Assets", "code.cs");
            File.WriteAllText(asset, "original");

            using var input = PlayProjectInput.Prepare(new BuildAppSettings { ProjectAbsoluteDir = source.FullName });
            var initial = input.Fingerprint;
            File.WriteAllText(Path.Combine(input.ProjectPath, "Assets", "mirror-only.txt"), "mirror");
            Assert.Equal(initial, input.Sync());

            File.WriteAllText(asset, "changed source text");
            Assert.NotEqual(initial, input.Sync());
        }
        finally
        {
            source.Delete(recursive: true);
        }
    }

    /// <summary>The editor's imports are shared with the mirror, and a newer one replaces the mirror's.</summary>
    [Fact]
    public void SyncSharesImportsAndReplacesAChangedOne()
    {
        var source = Directory.CreateTempSubdirectory("turian-play-input-imports-");
        try
        {
            Directory.CreateDirectory(Path.Combine(source.FullName, "Assets"));
            var id = Path.Combine(".Cache", "Assets", "by-guid", Guid.NewGuid().ToString("N"));
            var import = Path.Combine(source.FullName, id);
            Directory.CreateDirectory(Path.Combine(import, "children"));
            File.WriteAllText(Path.Combine(import, "primary.bin"), "first");
            File.WriteAllText(Path.Combine(import, "children", "child.json"), "child");
            File.WriteAllText(Path.Combine(import, "import.json"), "{}");

            using var input = PlayProjectInput.Prepare(new BuildAppSettings { ProjectAbsoluteDir = source.FullName });
            var mirror = Path.Combine(input.ProjectPath, id);

            Assert.Equal("first", File.ReadAllText(Path.Combine(mirror, "primary.bin")));
            Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(import, "import.json")),
                File.GetLastWriteTimeUtc(Path.Combine(mirror, "import.json")));
            // Child assets are rewritten in place, so the worker gets its own copy.
            File.WriteAllText(Path.Combine(mirror, "children", "child.json"), "worker's");
            Assert.Equal("child", File.ReadAllText(Path.Combine(import, "children", "child.json")));

            // An importer clears the folder before it writes.
            File.Delete(Path.Combine(import, "primary.bin"));
            File.WriteAllText(Path.Combine(import, "primary.bin"), "second");
            File.SetLastWriteTimeUtc(Path.Combine(import, "import.json"), DateTime.UtcNow.AddMinutes(1));
            input.Sync();

            Assert.Equal("second", File.ReadAllText(Path.Combine(mirror, "primary.bin")));
        }
        finally
        {
            source.Delete(recursive: true);
        }
    }

    /// <summary>A second session on the same project is refused while the first still holds the mirror.</summary>
    [Fact]
    public void PrepareRejectsSecondSessionWhileLocked()
    {
        var source = Directory.CreateTempSubdirectory("turian-play-input-lock-");
        try
        {
            Directory.CreateDirectory(Path.Combine(source.FullName, "Assets"));
            var settings = new BuildAppSettings { ProjectAbsoluteDir = source.FullName };
            using var first = PlayProjectInput.Prepare(settings);

            var error = Assert.Throws<IOException>(() => PlayProjectInput.Prepare(settings));

            Assert.Contains("already using the play input", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            source.Delete(recursive: true);
        }
    }

    /// <summary>Copies local package sources outside the project and rewrites the isolated manifest.</summary>
    [Fact]
    public void PrepareCopiesExternalLocalPackages()
    {
        var parent = Directory.CreateTempSubdirectory("turian-play-local-package-");
        try
        {
            var project = Path.Combine(parent.FullName, "project");
            var package = Path.Combine(parent.FullName, "local-package");
            Directory.CreateDirectory(Path.Combine(project, "Assets"));
            Directory.CreateDirectory(package);
            File.WriteAllText(Path.Combine(package, "source.cs"), "local source");
            new ProjectManifest
            {
                Dependencies = { ["user.test.local"] = "file:../../local-package" },
            }.Save(project);

            using var snapshot = PlayProjectInput.Prepare(new BuildAppSettings { ProjectAbsoluteDir = project });

            var copied = Path.Combine(snapshot.ProjectPath, "Bricks", "PlayPackages", "user.test.local");
            Assert.Equal("local source", File.ReadAllText(Path.Combine(copied, "source.cs")));
            var manifest = ProjectManifest.Load(snapshot.ProjectPath).Manifest;
            Assert.Equal("file:PlayPackages/user.test.local", manifest.Dependencies["user.test.local"]);
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }

    /// <summary>Copies an external package archive and points the snapshot manifest at that copy.</summary>
    [Fact]
    public void PrepareCopiesExternalPackageArchives()
    {
        var parent = Directory.CreateTempSubdirectory("turian-play-local-archive-");
        try
        {
            var project = Path.Combine(parent.FullName, "project");
            var archive = Path.Combine(parent.FullName, "local.brick");
            Directory.CreateDirectory(Path.Combine(project, "Assets"));
            File.WriteAllText(archive, "package archive");
            new ProjectManifest
            {
                Dependencies = { ["user.test.local"] = "file:../../local.brick" },
            }.Save(project);

            using var snapshot = PlayProjectInput.Prepare(new BuildAppSettings { ProjectAbsoluteDir = project });

            var copied = Path.Combine(snapshot.ProjectPath, "Bricks", "PlayPackages", "user.test.local.brick");
            Assert.Equal("package archive", File.ReadAllText(copied));
            var manifest = ProjectManifest.Load(snapshot.ProjectPath).Manifest;
            Assert.Equal("file:PlayPackages/user.test.local.brick", manifest.Dependencies["user.test.local"]);
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }
}

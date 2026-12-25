namespace Gaya.Tests;

/// <summary>
/// Resolving a project's packages from local folders, embedded folders and real git repositories created on the
/// fly, to any dependency depth.
/// </summary>
public sealed class PackageResolverTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-packages-{Guid.NewGuid():N}");
    readonly string project;
    readonly PackageStore store;

    /// <summary>Creates an empty project and store.</summary>
    public PackageResolverTests()
    {
        project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        store = new PackageStore(Path.Combine(root, "store"));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(root, recursive: true);
    }

    /// <summary>A package's own dependencies are fetched from the sources it names, to any depth.</summary>
    [Fact]
    public async Task DependenciesResolveTransitively()
    {
        Package("rules", "com.acme.rules", "1.0.0");
        Package("inventory", "com.acme.inventory", "1.1.0", ("com.acme.rules", "file:../rules"));
        Package("shop", "com.acme.shop", "2.0.0", ("com.acme.inventory", "file:../inventory"), ("com.acme.rules", "^1.0.0"));
        Manifest(("com.acme.shop", "file:../../shop"));

        var resolution = await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken);

        Assert.Equal(["com.acme.rules", "com.acme.inventory", "com.acme.shop"], resolution.Packages.Select(static p => p.Id));
        Assert.Equal([3, 2, 1], resolution.Packages.Select(static p => p.Depth));
    }

    /// <summary>A project still using the old Packages folder is renamed to Bricks when its manifest is read.</summary>
    [Fact]
    public void LegacyPackagesFolderIsRenamedToBricks()
    {
        Directory.CreateDirectory(Path.Combine(project, "Packages"));
        File.WriteAllText(Path.Combine(project, "Packages", ProjectManifest.FileName), "{}");

        _ = ProjectManifest.Load(project);

        Assert.True(File.Exists(Path.Combine(project, "Bricks", ProjectManifest.FileName)));
        Assert.False(Directory.Exists(Path.Combine(project, "Packages")));
    }

    /// <summary>A version range nobody satisfies fails, naming who asked.</summary>
    [Fact]
    public async Task UnsatisfiedRangesFail()
    {
        Package("rules", "com.acme.rules", "1.0.0");
        Package("shop", "com.acme.shop", "2.0.0", ("com.acme.rules", "^2.0.0"));
        Manifest(("com.acme.shop", "file:../../shop"), ("com.acme.rules", "file:../../rules"));

        var error = await Assert.ThrowsAsync<PackageException>(() => Resolver().ResolveAsync(project, TestContext.Current.CancellationToken));
        Assert.Contains("com.acme.shop requires com.acme.rules ^2.0.0", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A range with no provider asks for the package to be declared.</summary>
    [Fact]
    public async Task MissingProvidersFail()
    {
        Package("shop", "com.acme.shop", "2.0.0", ("com.acme.rules", "^1.0.0"));
        Manifest(("com.acme.shop", "file:../../shop"));

        var error = await Assert.ThrowsAsync<PackageException>(() => Resolver().ResolveAsync(project, TestContext.Current.CancellationToken));
        Assert.Contains("nothing provides", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A folder whose package id differs from the declared one is refused.</summary>
    [Fact]
    public async Task MismatchedIdsFail()
    {
        Package("rules", "com.acme.rules", "1.0.0");
        Manifest(("com.acme.other", "file:../../rules"));

        await Assert.ThrowsAsync<PackageException>(() => Resolver().ResolveAsync(project, TestContext.Current.CancellationToken));
    }

    /// <summary>An embedded package wins over the declared source.</summary>
    [Fact]
    public async Task EmbeddedPackagesWin()
    {
        Package("rules", "com.acme.rules", "1.0.0");
        var embedded = Package(Path.Combine("project", "Bricks", "rules"), "com.acme.rules", "1.0.1-fork");
        var manifest = PackageManifest.Load(embedded);
        manifest.Categories = ["engine:gameplay"];
        manifest.Save(embedded);
        Manifest(("com.acme.rules", "file:../../rules"));

        var package = Assert.Single((await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken)).Packages);

        Assert.Equal(PackageOrigin.Embedded, package.Origin);
        Assert.Equal("1.0.1-fork", package.Version.ToString());
    }

    /// <summary>A built-in package is read in place from the host's folder, read-only, and locked by its source.</summary>
    [Fact]
    public async Task BuiltinPackagesResolveFromTheHostFolder()
    {
        var builtin = Package(Path.Combine("host", "com.acme.rules"), "com.acme.rules", "1.0.0");
        Manifest(("com.acme.rules", "builtin:com.acme.rules"));

        var resolution = await Resolver(builtinDirectory: Path.Combine(root, "host"))
            .ResolveAsync(project, TestContext.Current.CancellationToken);

        var package = Assert.Single(resolution.Packages);
        Assert.Equal(PackageOrigin.Builtin, package.Origin);
        Assert.Equal(builtin, package.RootPath);
        Assert.True(package.IsReadOnly);
        Assert.Equal("builtin:com.acme.rules", resolution.Lock.Dependencies["com.acme.rules"].Source);
    }

    /// <summary>A built-in id the host does not ship fails, as does one naming another package.</summary>
    [Fact]
    public async Task UnknownBuiltinPackagesFail()
    {
        Package(Path.Combine("host", "com.acme.rules"), "com.acme.rules", "1.0.0");

        Manifest(("com.acme.shop", "builtin:com.acme.shop"));
        var missing = await Assert.ThrowsAsync<PackageException>(() =>
            Resolver(builtinDirectory: Path.Combine(root, "host")).ResolveAsync(project, TestContext.Current.CancellationToken));
        Assert.Contains("not a built-in package", missing.Message, StringComparison.Ordinal);

        Manifest(("com.acme.shop", "builtin:com.acme.rules"));
        await Assert.ThrowsAsync<PackageException>(() =>
            Resolver(builtinDirectory: Path.Combine(root, "host")).ResolveAsync(project, TestContext.Current.CancellationToken));
    }

    /// <summary>A host's default package is installed without being declared, unless the project declares it or opts out with null.</summary>
    [Fact]
    public async Task HostDefaultsApplyUnlessTheProjectDecides()
    {
        Package(Path.Combine("host", "com.acme.renderer"), "com.acme.renderer", "1.0.0");
        var resolver = new PackageResolver(store, new PackageResolverOptions
        {
            BuiltinDirectories = [Path.Combine(root, "host")],
            DefaultDependencies = new Dictionary<string, string> { ["com.acme.renderer"] = "builtin:com.acme.renderer" },
        });
        Manifest();

        var defaulted = Assert.Single((await resolver.ResolveAsync(project, TestContext.Current.CancellationToken)).Packages);
        Assert.Equal(("com.acme.renderer", PackageOrigin.Builtin), (defaulted.Id, defaulted.Origin));

        new ProjectManifest { Dependencies = { ["com.acme.renderer"] = null } }.Save(project);
        Assert.Empty((await resolver.ResolveAsync(project, TestContext.Current.CancellationToken)).Packages);
    }

    /// <summary>One package is fetched from a folder, a packed file or the built-ins, and must be the package asked for.</summary>
    [Fact]
    public async Task SinglePackagesAreFetchedFromEachSource()
    {
        var folder = Package("rules", "com.acme.rules", "1.0.0");
        var builtin = Package(Path.Combine("host", "com.acme.rules"), "com.acme.rules", "1.0.0");
        var packed = BrickArchive.Pack(folder, Path.Combine(root, "packed"), []);
        var resolver = Resolver(builtinDirectory: Path.Combine(root, "host"));
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(folder, (await resolver.FetchAsync("com.acme.rules", new FileSource(folder), token)).Folder);
        Assert.Equal(packed.Integrity, (await resolver.FetchAsync("com.acme.rules", new ArchiveSource(packed.Path), token)).Integrity);
        Assert.Equal(builtin, (await resolver.FetchAsync("com.acme.rules", new BuiltinSource("com.acme.rules"), token)).Folder);
        await Assert.ThrowsAsync<PackageException>(() => resolver.FetchAsync("com.acme.other", new FileSource(folder), token));
        await Assert.ThrowsAsync<PackageException>(() => resolver.FetchAsync("com.acme.rules", new FileSource(Path.Combine(root, "gone")), token));
    }

    /// <summary>
    /// A bake twin stands in for its source: a dependency on the source gets the twin, and declaring both is refused.
    /// </summary>
    [Fact]
    public async Task TwinsStandInForTheirSourceFromFolders()
    {
        var rules = Package("rules", "com.acme.rules", "1.0.0");
        var twin = Package("rules-bake", "com.acme.rules.bake", "1.0.0");
        var manifest = PackageManifest.Load(twin);
        manifest.BakeOf = new PackageBakeOf { Brick = "com.acme.rules", Version = SemanticVersion.Parse("1.0.0"), Integrity = "sha256-AAAA" };
        manifest.Save(twin);
        Package("shop", "com.acme.shop", "2.0.0", ("com.acme.rules", "^1.0.0"));
        Manifest(("com.acme.rules.bake", "file:../../rules-bake"), ("com.acme.shop", "file:../../shop"));

        var resolution = await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken);

        Assert.Equal(["com.acme.rules.bake", "com.acme.shop"], resolution.Packages.Select(static p => p.Id));

        Manifest(("com.acme.rules.bake", "file:../../rules-bake"), ("com.acme.rules", $"file:{rules}"));
        var both = await Assert.ThrowsAsync<PackageException>(() => Resolver().ResolveAsync(project, TestContext.Current.CancellationToken));
        Assert.Contains("are both installed", both.Message, StringComparison.Ordinal);
    }

    /// <summary>A leftover built-in folder without a manifest, such as build output from another branch, is not a brick.</summary>
    [Fact]
    public async Task BuiltinFoldersWithoutAManifestAreNotBuiltins()
    {
        Directory.CreateDirectory(Path.Combine(root, "host", "com.acme.physics", "Precast~", "lib"));
        Manifest(("com.acme.physics", "builtin:com.acme.physics"));

        var missing = await Assert.ThrowsAsync<PackageException>(() =>
            Resolver(builtinDirectory: Path.Combine(root, "host")).ResolveAsync(project, TestContext.Current.CancellationToken));

        Assert.Contains("not a built-in package", missing.Message, StringComparison.Ordinal);
        Assert.Contains(PackageManifest.FileName, missing.Message, StringComparison.Ordinal);
    }

    /// <summary>The user override remaps a package for one machine and marks the resolution as local.</summary>
    [Fact]
    public async Task UserOverridesRemapPackages()
    {
        Package("rules", "com.acme.rules", "1.0.0");
        Package("rules-dev", "com.acme.rules", "1.1.0-dev");
        Manifest(("com.acme.rules", "file:../../rules"));
        File.WriteAllText(Path.Combine(project, "Bricks", ProjectManifest.UserFileName),
            """{ "dependencies": { "com.acme.rules": "file:../../rules-dev" } }""");

        var resolution = await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken);

        Assert.Equal("1.1.0-dev", Assert.Single(resolution.Packages).Version.ToString());
        Assert.True(resolution.UsesUserOverride);
    }

    /// <summary>Packages built for another host, or another host version, are refused.</summary>
    [Fact]
    public async Task EnginesAreChecked()
    {
        var path = Package("rules", "com.acme.rules", "1.0.0");
        var manifest = PackageManifest.Load(path);
        manifest.Engines["engine"] = VersionRange.Parse("^2.0.0");
        manifest.Save(path);
        Manifest(("com.acme.rules", "file:../../rules"));

        await Assert.ThrowsAsync<PackageException>(() => Resolver().ResolveAsync(project, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A studio-only brick never becomes a project dependency, whether the project names it or a project brick
    /// pulls it in.
    /// </summary>
    [Fact]
    public async Task StudioOnlyBricksCannotBeProjectDependencies()
    {
        var studio = Package("theme", "com.acme.theme", "1.0.0");
        var manifest = PackageManifest.Load(studio);
        manifest.Scopes = [PackageScope.Studio];
        manifest.Save(studio);
        Package("shop", "com.acme.shop", "1.0.0", ("com.acme.theme", "file:../theme"));

        Manifest(("com.acme.theme", "file:../../theme"));
        await Assert.ThrowsAsync<PackageException>(() => Resolver().ResolveAsync(project, TestContext.Current.CancellationToken));

        Manifest(("com.acme.shop", "file:../../shop"));
        await Assert.ThrowsAsync<PackageException>(() => Resolver().ResolveAsync(project, TestContext.Current.CancellationToken));
    }

    /// <summary>A host can include Studio bricks in an individual project's resolution and lock.</summary>
    [Fact]
    public async Task ProjectCanIncludeStudioBricks()
    {
        var path = Package("tool", "com.acme.tool", "1.0.0");
        var manifest = PackageManifest.Load(path);
        manifest.Scopes = [PackageScope.Studio];
        manifest.LivePlugin = true;
        manifest.Save(path);
        Manifest(("com.acme.tool", "file:../../tool"));

        var resolver = new PackageResolver(store, new PackageResolverOptions { IncludeStudio = true });
        var resolved = await resolver.ResolveAsync(project, TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(resolved.Packages).Manifest.LivePlugin);
        Assert.Contains("com.acme.tool", resolved.Lock.Dependencies.Keys);
    }

    /// <summary>
    /// Only a brick that lists the project scope can be a project dependency: studio-only, game-only and
    /// studio-and-game bricks are all refused, while one that also lists project is accepted.
    /// </summary>
    [Theory]
    [InlineData(new[] { PackageScope.Studio }, false)]
    [InlineData(new[] { PackageScope.Game }, false)]
    [InlineData(new[] { PackageScope.Studio, PackageScope.Game }, false)]
    [InlineData(new[] { PackageScope.Project, PackageScope.Studio }, true)]
    public async Task OnlyProjectScopedBricksAreProjectDependencies(PackageScope[] scopes, bool accepted)
    {
        var path = Package("tool", "com.acme.tool", "1.0.0");
        var manifest = PackageManifest.Load(path);
        manifest.Scopes = [.. scopes];
        manifest.Save(path);
        Manifest(("com.acme.tool", "file:../../tool"));

        if (accepted)
        {
            Assert.Single((await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken)).Packages);
        }
        else
        {
            await Assert.ThrowsAsync<PackageException>(() => Resolver().ResolveAsync(project, TestContext.Current.CancellationToken));
        }
    }

    /// <summary>Categories must be prefixed by the package, one of its dependencies or a reserved prefix.</summary>
    [Fact]
    public void CategoryPrefixesAreChecked()
    {
        var path = Package("theme", "com.acme.theme", "1.0.0");
        var manifest = PackageManifest.Load(path);
        manifest.Categories = ["gaya:theme", "com.acme.theme:dark"];
        manifest.Save(path);
        Assert.Equal(2, PackageManifest.Load(path, ["gaya"]).Categories.Count);

        manifest.Categories = ["com.roblox:content"];
        manifest.Save(path);
        Assert.Throws<PackageException>(() => PackageManifest.Load(path, ["gaya"]));
    }

    /// <summary>
    /// A git source resolves its tag to a commit, extracts it read-only into the store, and stays on the locked
    /// commit when the tag later moves, until an update is asked for.
    /// </summary>
    [Fact]
    public async Task GitSourcesAreLockedToACommit()
    {
        var repository = Package("rules-repo", "com.acme.rules", "1.0.0");
        Git(repository, "init", "--quiet", "--initial-branch=main");
        var first = Commit(repository, "v1.0.0");
        Manifest(("com.acme.rules", $"git+file://{repository}#v1.0.0"));

        var resolution = await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken);
        var package = Assert.Single(resolution.Packages);
        Assert.Equal(first, package.Commit);
        Assert.StartsWith(store.Root, package.RootPath, StringComparison.Ordinal);
        Assert.True(File.GetAttributes(Path.Combine(package.RootPath, PackageManifest.FileName)).HasFlag(FileAttributes.ReadOnly));
        resolution.Lock.Save(project);

        var manifest = PackageManifest.Load(repository);
        manifest.Version = SemanticVersion.Parse("1.0.1");
        manifest.Save(repository);
        var second = Commit(repository, "v1.0.0", force: true);

        Assert.Equal(first, Assert.Single((await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken)).Packages).Commit);
        Assert.Equal(first, Assert.Single((await Resolver(locked: true).ResolveAsync(project, TestContext.Current.CancellationToken)).Packages).Commit);

        var updated = Assert.Single((await new PackageResolver(store, new PackageResolverOptions { Update = null })
            .ResolveAsync(project, TestContext.Current.CancellationToken)).Packages);
        Assert.Equal(second, updated.Commit);
        Assert.Equal("1.0.1", updated.Version.ToString());
    }

    /// <summary>
    /// A git source extracts the committed bytes whatever the user's line-ending settings, so its integrity, and the
    /// lock recording it, is the same on every OS.
    /// </summary>
    [Fact]
    public async Task GitSourcesExtractTheSameBytesOnEveryOs()
    {
        var repository = Package("rules-repo", "com.acme.rules", "1.0.0");
        File.WriteAllText(Path.Combine(repository, ".gitattributes"), "* text=auto\n");
        File.WriteAllText(Path.Combine(repository, "rules.txt"), "first\nsecond\n");
        Git(repository, "init", "--quiet", "--initial-branch=main");
        Commit(repository, "v1.0.0");
        Manifest(("com.acme.rules", $"git+file://{repository}#v1.0.0"));

        var package = Assert.Single((await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken)).Packages);

        Assert.Equal("first\nsecond\n", File.ReadAllText(Path.Combine(package.RootPath, "rules.txt")));
        Assert.DoesNotContain('\r', File.ReadAllText(Path.Combine(package.RootPath, PackageManifest.FileName)));
    }

    /// <summary>Installing locked fails when the manifest asks for something the lock does not record.</summary>
    [Fact]
    public async Task LockedInstallsFailOnDrift()
    {
        Package("rules", "com.acme.rules", "1.0.0");
        Manifest(("com.acme.rules", "file:../../rules"));
        (await Resolver().ResolveAsync(project, TestContext.Current.CancellationToken)).Lock.Save(project);

        Package("extra", "com.acme.extra", "1.0.0");
        Manifest(("com.acme.rules", "file:../../rules"), ("com.acme.extra", "file:../../extra"));

        await Assert.ThrowsAsync<PackageException>(() => Resolver(locked: true).ResolveAsync(project, TestContext.Current.CancellationToken));
    }

    PackageResolver Resolver(bool locked = false, string? builtinDirectory = null) => new(store, new PackageResolverOptions
    {
        BuiltinDirectories = builtinDirectory is null ? [] : [builtinDirectory],
        ReservedCategoryPrefixes = ["engine"],
        Hosts = new Dictionary<string, SemanticVersion> { ["engine"] = SemanticVersion.Parse("1.2.0") },
        Locked = locked,
    });

    string Package(string folder, string id, string version, params (string Id, string Spec)[] dependencies)
    {
        var path = Path.Combine(root, folder);
        Directory.CreateDirectory(path);
        new PackageManifest
        {
            Name = id,
            Version = SemanticVersion.Parse(version),
            Dependencies = dependencies.ToDictionary(static d => d.Id, static d => d.Spec),
        }.Save(path);
        return path;
    }

    void Manifest(params (string Id, string Spec)[] dependencies) =>
        new ProjectManifest { Dependencies = dependencies.ToDictionary(static d => d.Id, static d => (string?)d.Spec) }
            .Save(project);

    static string Commit(string repository, string tag, bool force = false)
    {
        Git(repository, "add", "-A");
        Git(repository, "-c", "user.name=test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", tag);
        Git(repository, force ? ["tag", "-f", tag] : ["tag", tag]);
        return Git(repository, "rev-parse", "HEAD").Trim();
    }

    static string Git(string directory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, process.StandardError.ReadToEnd());
        return output;
    }
}

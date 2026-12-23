using System.Text.Json;

namespace Gaya.Tests;

/// <summary>Plugins installed into the application through studio-scope packages.</summary>
public sealed class PackagedPluginsTests : IDisposable
{
    static readonly Dictionary<string, SemanticVersion> Hosts = new() { ["gaya"] = SemanticVersion.Parse("1.0.0") };

    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-studio-{Guid.NewGuid():N}");
    readonly string studio;

    /// <summary>Creates an empty studio folder.</summary>
    public PackagedPluginsTests()
    {
        studio = Path.Combine(root, "studio");
        Directory.CreateDirectory(studio);
    }

    /// <inheritdoc/>
    public void Dispose() => TestFiles.Delete(root);

    /// <summary>A studio package's compiled plugin is loaded and discoverable by the host.</summary>
    [Fact]
    public void StudioPackagesContributePlugins()
    {
        var assemblyName = $"Acme.Theme{Guid.NewGuid():N}";
        Package("theme", "com.acme.theme", [PackageScope.Studio], assemblyName);
        Manifest(("com.acme.theme", "file:../../theme"));

        var loaded = Assert.Single(PackagedPlugins.Load(new StudioBricks(studio, Hosts), NullLogger.Instance).Assemblies);

        Assert.Equal(assemblyName, loaded.GetName().Name);
        Assert.Contains(loaded.GetTypes(), static type => type.GetCustomAttribute<PluginAttribute>() is not null);
        Assert.True(File.Exists(Path.Combine(studio, "Bricks", LockFile.FileName)));
    }

    /// <summary>Independent plugin assemblies in both declared precast folders load in role order.</summary>
    [Fact]
    public void V2StudioPluginsAggregateRoleFolders()
    {
        var firstName = $"Acme.First{Guid.NewGuid():N}";
        var secondName = $"Acme.Second{Guid.NewGuid():N}";
        Package("theme", "com.acme.theme", [PackageScope.Studio], firstName);
        Package("other", "com.acme.other", [PackageScope.Studio], secondName);
        var folder = Path.Combine(root, "theme");
        Directory.CreateDirectory(Path.Combine(folder, "Brick~"));
        Directory.Move(Path.Combine(folder, "Precast~"), Path.Combine(folder, "Brick~", "First"));
        Directory.Move(Path.Combine(root, "other", "Precast~"), Path.Combine(folder, "Brick~", "Second"));
        var manifest = PackageManifest.Load(folder);
        manifest.UsesId = true;
        manifest.Roles[BrickLayout.Precast] = JsonSerializer.SerializeToElement(new[] { "Brick~/First", "Brick~/Second" });
        manifest.Save(folder);
        Manifest(("com.acme.theme", "file:../../theme"));

        var result = PackagedPlugins.Load(new StudioBricks(studio, Hosts), NullLogger.Instance);
        Assert.Equal([firstName, secondName], result.Assemblies.Select(static assembly => assembly.GetName().Name));
        Assert.All(result.Assemblies, static assembly =>
            Assert.Contains(assembly.GetTypes(), static type => type.GetCustomAttribute<PluginAttribute>() is not null));
    }

    /// <summary>A package made for projects only is not loaded into the application.</summary>
    [Fact]
    public void ProjectOnlyPackagesAreRefused()
    {
        Package("tool", "com.acme.tool", [], $"Acme.Tool{Guid.NewGuid():N}");
        Manifest(("com.acme.tool", "file:../../tool"));

        Assert.Empty(PackagedPlugins.Load(new StudioBricks(studio, Hosts), NullLogger.Instance).Assemblies);
    }

    /// <summary>A built-in studio brick loads from the host's built-in folder the workspace is given.</summary>
    [Fact]
    public void BuiltinStudioBricksLoadFromTheWorkspaceBuiltins()
    {
        var builtins = Path.Combine(root, "builtins");
        var assemblyName = $"Acme.Look{Guid.NewGuid():N}";
        Package(Path.Combine("builtins", "com.acme.look"), "com.acme.look", [PackageScope.Studio], assemblyName);
        Manifest(("com.acme.look", "builtin:com.acme.look"));
        var workspace = new StudioBricks(studio, Hosts, new PackageStore(Path.Combine(root, "store")),
            builtinDirectories: [builtins]);

        var loaded = PackagedPlugins.Load(workspace, NullLogger.Instance);

        Assert.Equal("com.acme.look", Assert.Single(loaded.Packages).Id);
        Assert.Equal(assemblyName, Assert.Single(loaded.Assemblies).GetName().Name);
    }

    /// <summary>Without a studio manifest nothing is loaded.</summary>
    [Fact]
    public void NoManifestLoadsNothing() => Assert.Empty(PackagedPlugins.Load(new StudioBricks(studio, Hosts), NullLogger.Instance).Assemblies);

    /// <summary>Default bricks load without a manifest, beside a brick that does not resolve, and not once disabled.</summary>
    [Fact]
    public void DefaultBricksLoadUnlessDisabled()
    {
        var assemblyName = $"Acme.Tools{Guid.NewGuid():N}";
        Package(Path.Combine("builtins", "com.acme.tools"), "com.acme.tools", [PackageScope.Studio], assemblyName);
        var workspace = new StudioBricks(studio, Hosts, new PackageStore(Path.Combine(root, "store")),
            builtinDirectories: [Path.Combine(root, "builtins")], defaultBricks: ["com.acme.tools", "com.acme.unshipped"]);

        Assert.Single(PackagedPlugins.Load(workspace, NullLogger.Instance).Assemblies);
        Assert.False(workspace.HasManifest);

        Manifest(("com.acme.missing", "file:../../missing"));
        Assert.Single(PackagedPlugins.Load(workspace, NullLogger.Instance).Assemblies);

        Manifest(("com.acme.tools", "file:../../missing"));
        Assert.Single(PackagedPlugins.Load(workspace, NullLogger.Instance).Assemblies);

        Manifest();
        Assert.Equal("com.acme.tools", Assert.Single(workspace.Resolve()).Id);
        Assert.Equal("com.acme.tools", Assert.Single(workspace.ResolveAll(locked: true).Packages).Id);
        workspace.Disable("com.acme.tools");
        Assert.Empty(PackagedPlugins.Load(workspace, NullLogger.Instance).Assemblies);

        workspace.Add("com.acme.tools", null);
        Assert.Equal(PackageOrigin.Builtin, Assert.Single(workspace.Resolve()).Origin);
    }

    void Package(string folder, string id, List<PackageScope> scopes, string assemblyName)
    {
        var path = Path.Combine(root, folder);
        Directory.CreateDirectory(Path.Combine(path, PackagedPlugins.LibraryDirectoryName));
        new PackageManifest { Name = id, Version = SemanticVersion.Parse("1.0.0"), Scopes = scopes }.Save(path);

        var source = $$"""
            [Gaya.Sdk.Plugin("{{id}}", "Acme Theme")]
            public sealed class ThemePlugin : Gaya.Sdk.IPlugin
            {
                public void Configure(Gaya.Sdk.IPluginContext context) { }
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(static p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(typeof(IPlugin).Assembly.Location));
        var compilation = CSharpCompilation.Create(assemblyName, [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var result = compilation.Emit(Path.Combine(path, PackagedPlugins.LibraryDirectoryName, $"{assemblyName}.dll"));
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }

    void Manifest(params (string Id, string Spec)[] dependencies) =>
        new ProjectManifest { Dependencies = dependencies.ToDictionary(static d => d.Id, static d => (string?)d.Spec) }
            .Save(studio);
}

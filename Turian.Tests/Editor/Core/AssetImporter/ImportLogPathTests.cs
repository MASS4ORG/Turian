namespace Turian.Tests;

/// <summary>
/// Checks that import log lines name the source asset by project-relative path with its id in parentheses, and
/// never print the project's absolute folder or a cache path.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class ImportLogPathTests : IAsyncLifetime
{
    readonly string? previousStore = Environment.GetEnvironmentVariable(PackageStore.StoreVariable);
    readonly GeneratedFbxFixture fixture = new();
    readonly string root = Path.Combine(Path.GetTempPath(), $"turian-log-{Guid.NewGuid():N}");
    readonly CapturingLogFactory logs = new();
    string project = "";

    string Assets => Path.Combine(project, "Assets");

    string CubeSource => Path.Combine(Assets, "Models", "cube.fbx");

    /// <summary>Creates a project holding the generated FBX and the cube, and captures logs.</summary>
    public async ValueTask InitializeAsync()
    {
        Environment.SetEnvironmentVariable(PackageStore.StoreVariable, Path.Combine(root, "store"));
        project = (await new ProjectBootstrapper().CreateAsync(Path.Combine(root, "project")))!;
        ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
        var models = Directory.CreateDirectory(Path.Combine(Assets, "Models")).FullName;
        File.Copy(fixture.FbxPath, Path.Combine(models, "scene.fbx"));
        Directory.CreateDirectory(Path.Combine(models, "Textures"));
        foreach (var texture in GeneratedFbxFixture.TextureFiles)
        {
            File.Copy(Path.Combine(fixture.Directory, texture), Path.Combine(models, texture));
        }

        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cube.fbx"), CubeSource);
        Log.Configure(logs);
    }

    /// <summary>Restores the ambient logger and the brick store, and removes the project and the fixture.</summary>
    public ValueTask DisposeAsync()
    {
        Log.Configure(NullLoggerFactory.Instance);
        Environment.SetEnvironmentVariable(PackageStore.StoreVariable, previousStore);
        fixture.Dispose();
        PrecastBrickFixture.DeleteTree(root);
        return ValueTask.CompletedTask;
    }

    /// <summary>No line of a first, reuse or forced scan names the project folder or a cache path.</summary>
    [Fact]
    public void ImportLogs_NeverPrintAnAbsolutePath()
    {
        Scan(force: false);
        Scan(force: false);
        Scan(force: true);

        Assert.NotEmpty(logs.Messages);
        Assert.DoesNotContain(logs.Messages, message => message.Contains(project, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(root, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains('\\', StringComparison.Ordinal));
        Assert.Contains(logs.Messages, static message => message.EndsWith(
            " asset files in Assets", StringComparison.Ordinal));
    }

    /// <summary>The import-into-cache line names the source with its id and a project-relative cache target.</summary>
    [Fact]
    public void ImportIntoCacheLine_NamesTheSourceAndARelativeTarget()
    {
        Scan(force: false);

        var id = Asset.Load(CubeSource + ".meta")!.Id;
        Assert.Contains(logs.Messages, message => message.StartsWith(
            $"Imported asset Assets/Models/cube.fbx ({id}) into cache: .Cache/", StringComparison.Ordinal));
    }

    /// <summary>The FBX import line names the source by project-relative path, then its id in parentheses.</summary>
    [Fact]
    public void FbxImportLine_NamesTheSourceAndItsGuid()
    {
        Scan(force: false);

        var id = Asset.Load(CubeSource + ".meta")!.Id;
        Assert.Contains(logs.Messages, message => message.StartsWith(
            $"Imported FBX Assets/Models/cube.fbx ({id}):", StringComparison.Ordinal));
    }

    void Scan(bool force)
    {
        var settings = new SettingsService();
        settings.Set(SettingsService.Load(project)!);
        using var importer = new AssetImporter(logs.CreateLogger("Import"), new AssetDatabase(), settings);
        importer.GenerateMetaFiles(Assets, progress: null, force);
    }
}

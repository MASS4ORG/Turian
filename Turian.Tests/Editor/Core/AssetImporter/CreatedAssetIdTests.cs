namespace Turian.Tests;

/// <summary>An asset created while Studio watches the project keeps the id its creator gave it.</summary>
public sealed class CreatedAssetIdTests : IDisposable
{
    readonly string project = Directory.CreateTempSubdirectory("turian-created-id-").FullName;

    /// <summary>Creates a project without the renderer brick, whose packages a scan would restore.</summary>
    public CreatedAssetIdTests()
    {
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
    }

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(project, recursive: true);

    /// <summary>
    /// The watcher sees a new build profile before its meta exists. Giving it another id made the project lose the
    /// profile: Build Profiles, which finds it by id, listed nothing.
    /// </summary>
    [Fact]
    public async Task ProfilesAddedWhileWatchedStayInTheProject()
    {
        var settings = new AppSettings { Title = "Ids", ProjectAbsoluteDir = project };
        ProjectSettingsFiles.CreateProjectAsset(settings, [], []);
        var service = new SettingsService();
        service.Set(settings);
        var database = new AssetDatabase();
        using var build = new BuildManager(settings, NullLogger.Instance);
        using var importer = new AssetImporter(NullLogger.Instance, database, service, build);
        importer.StartMonitoring(cancellationToken: TestContext.Current.CancellationToken);

        for (var count = 1; count <= 5; count++)
        {
            var path = ProjectSettingsFiles.AddBuildProfile(settings, BuildTarget.Client);
            for (var i = 0; i < 100 && database.Assets.Values.All(r => Path.GetFileName(r.SourceRelativePath) != Path.GetFileName(path)); i++)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.Equal(Serializer.Load<DataAsset>(path)!.Id, Asset.Load($"{path}.meta")!.Id);
            Assert.Equal(count, BuildProfiles.List(settings).Count);
        }
    }

    /// <summary>
    /// Importing a changed asset leaves a meta that is already right alone. Writing it again could replace one that
    /// the asset's creator wrote at the same moment.
    /// </summary>
    [Fact]
    public void ChangedAssetsKeepTheirMetaFile()
    {
        var service = new SettingsService();
        service.Set(new AppSettings { Title = "Ids", ProjectAbsoluteDir = project });
        using var importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), service);
        var assets = Path.Combine(project, "Assets");
        var path = Path.Combine(assets, "Level.prefab");
        File.WriteAllText(path, Serializer.Serialize(new Node { Name = "One" }));
        importer.GenerateMetaFiles(assets, cancellationToken: TestContext.Current.CancellationToken);
        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc($"{path}.meta", written);

        File.WriteAllText(path, Serializer.Serialize(new Node { Name = "Two" }));
        importer.ReimportNow(path);

        Assert.Equal(written, File.GetLastWriteTimeUtc($"{path}.meta"));
    }

    /// <summary>A meta caught while its creator writes it is empty; it is left to the creator, unless it stays so.</summary>
    [Fact]
    public void AMetaBeingWrittenIsNotReplaced()
    {
        var service = new SettingsService();
        service.Set(new AppSettings { Title = "Ids", ProjectAbsoluteDir = project });
        using var importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), service);
        var assets = Path.Combine(project, "Assets");
        importer.GenerateMetaFiles(assets, cancellationToken: TestContext.Current.CancellationToken);
        var path = Path.Combine(assets, "Level.prefab");
        File.WriteAllText(path, Serializer.Serialize(new Node { Name = "One" }));
        File.WriteAllText($"{path}.meta", "");

        importer.ReimportNow(path);
        Assert.Equal("", File.ReadAllText($"{path}.meta"));

        File.SetLastWriteTimeUtc($"{path}.meta", DateTime.UtcNow.AddMinutes(-1));
        importer.ReimportNow(path);
        Assert.IsType<Prefab>(Asset.Load($"{path}.meta"));
    }
}

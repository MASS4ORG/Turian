namespace Turian.Tests;

/// <summary>A meta file goes away with the asset it describes, whether Studio was open at the time or not.</summary>
public sealed class OrphanMetaTests : IDisposable
{
    readonly string project = Directory.CreateTempSubdirectory("turian-orphan-meta-").FullName;

    string Assets => Path.Combine(project, "Assets");

    /// <summary>Creates a project without the renderer brick, whose packages a scan would restore.</summary>
    public OrphanMetaTests()
    {
        Directory.CreateDirectory(Path.Combine(Assets, "Models"));
        ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Directory.Delete(project, recursive: true);
    }

    /// <summary>Moving a file out of the project while it is watched removes its meta, even when it never imported.</summary>
    [Theory]
    [InlineData("notes.txt")]
    [InlineData("Old Model.fbx")]
    public async Task MovingASourceOutWhileWatchedRemovesItsMeta(string name)
    {
        var source = Path.Combine(Assets, "Models", name);
        await File.WriteAllTextAsync(source, "not a model", TestContext.Current.CancellationToken);
        using var importer = Importer();
        importer.StartMonitoring(cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(File.Exists($"{source}.meta"));

        File.Move(source, Path.Combine(project, name));

        for (var i = 0; i < 100 && File.Exists($"{source}.meta"); i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.False(File.Exists($"{source}.meta"));
    }

    /// <summary>
    /// A file moved out while Studio was closed leaves a meta the next scan moves to the trash; a script's meta, which
    /// holds the id scenes store its component by, stays.
    /// </summary>
    [Fact]
    public void ScanningTrashesTheMetasOfMissingSources()
    {
        var source = Path.Combine(Assets, "Models", "notes.txt");
        var kept = Path.Combine(Assets, "kept.txt");
        var script = Path.Combine(Assets, "Player.cs.meta");
        File.WriteAllText(source, "a");
        File.WriteAllText(kept, "b");
        File.WriteAllText(script, "{}");
        using (var first = Importer())
        {
            first.GenerateMetaFiles(Assets, cancellationToken: TestContext.Current.CancellationToken);
        }

        var meta = File.ReadAllText($"{source}.meta");
        File.Delete(source);
        using var second = Importer();
        second.GenerateMetaFiles(Assets, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(File.Exists($"{source}.meta"));
        Assert.True(File.Exists($"{kept}.meta"));
        Assert.True(File.Exists(script));
        var trashed = Assert.Single(Directory.GetFiles(Path.Combine(project, ".Cache", "Trash"), "*", SearchOption.AllDirectories));
        Assert.Equal(meta, File.ReadAllText(trashed));
    }

    AssetImporter Importer()
    {
        var settings = new SettingsService();
        settings.Set(new AppSettings { Title = "Game", ProjectAbsoluteDir = project });
        return new AssetImporter(NullLogger.Instance, new AssetDatabase(), settings);
    }
}

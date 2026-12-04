namespace Turian.Tests;

/// <summary>Loading a saved asset database restores its records, and a missing file leaves it empty.</summary>
public sealed class AssetDatabaseLoadTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-db-load-").FullName;

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>A path that does not exist is not an error; there is simply nothing to load.</summary>
    [Fact]
    public void MissingFileLeavesTheCatalogEmpty()
    {
        var database = new AssetDatabase();

        database.LoadDatabase(Path.Combine(root, "missing.json"));

        Assert.Empty(database.Assets);
    }

    /// <summary>Records written by <see cref="AssetDatabase.SaveDatabase"/> come back under their ids.</summary>
    [Fact]
    public void RestoresSavedRecords()
    {
        var id = Guid.NewGuid();
        var path = Path.Combine(root, "database.json");
        var saved = new AssetDatabase();
        saved.Assets[id] = new AssetRecord { AssetId = id, ProjectRootPath = root, AssetTypeName = "Texture" };
        saved.SaveDatabase(path);

        var loaded = new AssetDatabase();
        loaded.LoadDatabase(path);

        var record = Assert.Single(loaded.Assets.Values);
        Assert.Equal(id, record.AssetId);
        Assert.Equal("Texture", record.AssetTypeName);
    }

    /// <summary>A blank path is a caller error.</summary>
    [Fact]
    public void RejectsABlankPath() =>
        Assert.Throws<ArgumentException>(static () => new AssetDatabase().LoadDatabase(" "));
}

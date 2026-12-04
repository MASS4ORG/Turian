namespace Turian.Tests;

/// <summary>Tools that run without Studio read the same settings page values Studio wrote.</summary>
public sealed class UserSettingsFileTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-user-settings-").FullName;

    string FilePath => Path.Combine(root, "settings.json");

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(root, recursive: true);

    [Gaya.EditorSetting("Test Page", Id = "test.page")]
    sealed class Page
    {
        public int Count { get; set; } = 1;

        public string Name { get; set; } = "default";

        public int ReadOnly { get; } = 7;
    }

    sealed class Unmarked
    {
        public int Count { get; set; } = 1;
    }

    /// <summary>The page's own section fills its writable properties and leaves the others alone.</summary>
    [Fact]
    public void LoadAppliesItsSectionAndSkipsReadOnlyProperties()
    {
        File.WriteAllText(FilePath, """{ "test.page": { "Count": 3, "Name": "saved", "ReadOnly": 9 } }""");

        var page = UserSettingsFile.Load(new Page(), FilePath);

        Assert.Equal(3, page.Count);
        Assert.Equal("saved", page.Name);
        Assert.Equal(7, page.ReadOnly);
    }

    /// <summary>A missing file, section or attribute leaves the page as it was.</summary>
    [Fact]
    public void LoadKeepsDefaultsWhenTheSourceIsMissing()
    {
        Assert.Equal(1, UserSettingsFile.Load(new Page(), FilePath).Count);

        File.WriteAllText(FilePath, """{ "other.page": { "Count": 3 } }""");
        Assert.Equal(1, UserSettingsFile.Load(new Page(), FilePath).Count);

        Assert.Equal(1, UserSettingsFile.Load(new Unmarked(), FilePath).Count);
    }

    /// <summary>An unreadable file keeps the page's values rather than failing the tool.</summary>
    [Fact]
    public void LoadIgnoresMalformedJson()
    {
        File.WriteAllText(FilePath, "{ not json");

        Assert.Equal(1, UserSettingsFile.Load(new Page(), FilePath).Count);
    }

    /// <summary>A value of the wrong kind keeps that property's default and the other values still apply.</summary>
    [Fact]
    public void LoadKeepsDefaultForAWrongKindValue()
    {
        File.WriteAllText(FilePath, """{ "test.page": { "Count": "many", "Name": "kept" } }""");

        var page = UserSettingsFile.Load(new Page(), FilePath);

        Assert.Equal(1, page.Count);
        Assert.Equal("kept", page.Name);
    }
}

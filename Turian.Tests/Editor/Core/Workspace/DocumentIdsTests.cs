namespace Turian.Tests.Editor;

/// <summary>How the workspace names its documents and files them in the undo history.</summary>
public sealed class DocumentIdsTests
{
    /// <summary>An asset's id is its GUID in the default form.</summary>
    [Fact]
    public void AnAssetIdIsItsGuid()
    {
        var id = Guid.NewGuid();

        Assert.Equal(id.ToString(), DocumentIds.ForAsset(id));
    }

    /// <summary>A file's id carries its full path, so the same file has one id whatever way it is reached.</summary>
    [Fact]
    public void AFileIdIsItsFullPath()
    {
        var folder = Path.Combine(Path.GetTempPath(), "turian-ids");
        var direct = Path.Combine(folder, "a.txt");
        var indirect = Path.Combine(folder, "sub", "..", "a.txt");

        Assert.Equal(DocumentIds.ForFile(direct), DocumentIds.ForFile(indirect));
        Assert.NotEqual(DocumentIds.ForFile(direct), DocumentIds.ForFile(Path.Combine(folder, "b.txt")));
        Assert.EndsWith("a.txt", DocumentIds.ForFile(direct), StringComparison.Ordinal);
        Assert.False(Guid.TryParse(DocumentIds.ForFile(direct), out _));
    }

    /// <summary>A blank path has no id.</summary>
    [Fact]
    public void ABlankPathHasNoId() => Assert.Throws<ArgumentException>(static () => DocumentIds.ForFile(" "));

    /// <summary>An asset document is filed under its own GUID, any other under one derived from its id.</summary>
    [Fact]
    public void HistoryKeysAreStableAndDistinct()
    {
        var asset = Guid.NewGuid();
        var one = DocumentIds.ForFile(Path.Combine(Path.GetTempPath(), "one.txt"));
        var two = DocumentIds.ForFile(Path.Combine(Path.GetTempPath(), "two.txt"));

        Assert.Equal(asset, DocumentIds.HistoryKey(DocumentIds.ForAsset(asset)));
        Assert.Equal(DocumentIds.HistoryKey(one), DocumentIds.HistoryKey(one));
        Assert.NotEqual(DocumentIds.HistoryKey(one), DocumentIds.HistoryKey(two));
        Assert.NotEqual(Guid.Empty, DocumentIds.HistoryKey(one));
        Assert.Throws<ArgumentNullException>(static () => DocumentIds.HistoryKey(null!));
    }

    /// <summary>A path is inside a folder only below it, not beside it under a similar name.</summary>
    [Fact]
    public void IsInsideNeedsTheFolderItself()
    {
        var folder = Path.Combine(Path.GetTempPath(), "turian-inside");

        Assert.True(DocumentIds.IsInside(folder, Path.Combine(folder, "a", "b.txt")));
        Assert.True(DocumentIds.IsInside(folder + Path.DirectorySeparatorChar, Path.Combine(folder, "b.txt")));
        Assert.False(DocumentIds.IsInside(folder, folder));
        Assert.False(DocumentIds.IsInside(folder, folder + "-other" + Path.DirectorySeparatorChar + "b.txt"));
        Assert.False(DocumentIds.IsInside(folder, Path.Combine(folder, "..", "b.txt")));
        Assert.Equal(OperatingSystem.IsWindows(),
            DocumentIds.IsInside(folder, Path.Combine(folder.ToUpperInvariant(), "b.txt")));
    }
}

namespace Turian.Tests;

/// <summary>Checks Details view metadata, identity and viewport behavior.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetBrowserDetailsTests
{
    /// <summary>Zero-byte files remain distinct from folders whose sizes are unavailable.</summary>
    [Fact]
    public void DetailsRowsKeepZeroByteSizeAndStablePathIdentity()
    {
        using var browser = new AssetBrowserHarness(AssetBrowserViewMode.Details);
        var emptyFile = Path.Combine(browser.Root, "empty.txt");
        WriteAsset(emptyFile, "");
        browser.Panel.Rescan(browser.Root);
        browser.Frame();

        var rows = browser.Field<IReadOnlyList<AssetBrowserTableRow>>("detailsRows");
        var row = Assert.Single(rows, candidate => candidate.Entry.AbsolutePath == emptyFile);
        Assert.Equal(0, row.Size);

        var source = browser.Field<ListTableSource<AssetBrowserTableRow>>("detailsSource");
        var index = Enumerable.Range(0, source.RowCount).Single(i => source[i].Entry.AbsolutePath == emptyFile);
        Assert.Equal(emptyFile, source.GetRowIdentity(index).Key);
    }

    /// <summary>Ten thousand rows retain lazy metadata and only construct viewport nodes.</summary>
    [Fact]
    public void LargeDetailsFolderBuildsOnlyVisibleRowsAndDefersMetadata()
    {
        using var browser = new AssetBrowserHarness(AssetBrowserViewMode.Details, width: 1000, height: 600);
        var largeFolder = Path.Combine(browser.Root, "Large");
        Directory.CreateDirectory(largeFolder);
        for (var index = 0; index < 10_000; index++)
        {
            WriteAsset(Path.Combine(largeFolder, $"asset-{index:D5}.txt"), "content");
        }

        browser.Panel.Rescan(browser.Root);
        browser.Invoke("NavigateTo", largeFolder);
        browser.Frame();

        var rows = browser.Field<IReadOnlyList<AssetBrowserTableRow>>("detailsRows");
        Assert.Equal(10_000, rows.Count);
        Assert.True(rows.Count(static row => typeof(AssetBrowserTableRow)
            .GetField("values", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(row) is Lazy<(long? Size, long? Modified)> { IsValueCreated: true }) < 100);
        Assert.True(browser.Nodes().Count() < rows.Count);
    }

    /// <summary>All four details columns sort and their column choices and sort order survive restoration.</summary>
    [Fact]
    public void DetailsSortAndColumnChoicesPersist()
    {
        using var browser = new AssetBrowserHarness(AssetBrowserViewMode.Details);
        var sortFolder = Path.Combine(browser.Root, "Sort");
        Directory.CreateDirectory(sortFolder);
        WriteAsset(Path.Combine(sortFolder, "small.txt"), "x");
        WriteAsset(Path.Combine(sortFolder, "large.txt"), "longer");
        browser.Panel.Rescan(browser.Root);
        browser.Invoke("NavigateTo", sortFolder);
        browser.Frame();

        var columns = browser.Field<TableColumns<AssetBrowserTableRow>>("detailsColumns");
        Assert.Equal(["name", "type", "size", "modified"], columns.Select(static column => column.Id));
        Assert.All(columns, static column => Assert.True(column.Sortable));

        var state = browser.Field<TableState>("detailsState");
        var source = browser.Field<ListTableSource<AssetBrowserTableRow>>("detailsSource");
        state.SortBy(source, columns[2]);
        source.BeginFrame(100);
        Assert.EndsWith("small.txt", source[0].Entry.AbsolutePath);
        state.SortBy(source, columns[3]);
        state.Columns.SetVisible(columns[1], false);
        browser.Invoke("PersistDetailsTableIfChanged");

        var saved = Assert.IsType<AssetBrowserTableSnapshot>(browser.Preferences.DetailsTable);
        Assert.Equal(["modified", "size"], saved.Sort.Select(static sort => sort.Id));
        Assert.Contains(saved.Columns, static column => column.Id == "type" && !column.Visible);

        var restored = new TableState();
        restored.Restore(AssetBrowserDetailsTable.RestoreSnapshot(saved), columns, source);
        Assert.Equal("modified", restored.Sort.Primary?.Column.Id);
        Assert.False(restored.Columns.IsVisible(columns[1]));
    }

    /// <summary>The Asset Tree exposes a favorite toggle without adding a column to split panes.</summary>
    [Fact]
    public void FavoriteColumnAppearsOnlyInAssetTreeMode()
    {
        using var tree = new AssetBrowserHarness(AssetBrowserViewMode.Tree);
        Assert.Contains(tree.Nodes(), static node => node.Id.StartsWith("treeview/row", StringComparison.Ordinal)
            && node.Id.EndsWith("/favorite", StringComparison.Ordinal));

        using var split = new AssetBrowserHarness(AssetBrowserViewMode.Split);
        Assert.DoesNotContain(split.Nodes(), static node => node.Id.StartsWith("treeview/row", StringComparison.Ordinal)
            && node.Id.EndsWith("/favorite", StringComparison.Ordinal));
    }

    static void WriteAsset(string path, string content)
    {
        File.WriteAllText(path, content);
        Serializer.Save(path + ".meta", new Asset { Id = Guid.NewGuid(), RelativePath = path });
    }
}

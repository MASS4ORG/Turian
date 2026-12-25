namespace Turian.Tests.Editor;

/// <summary>Closing the active document returns to the one used before it.</summary>
[Collection(SerialTests.Name)]
public sealed class WorkspaceTabHistoryTests : IDisposable
{
    readonly DocumentProject project = new();
    readonly List<AssetWrapper?> activated = [];

    AssetWorkspace Workspace => project.Workspace;

    /// <inheritdoc />
    public void Dispose() => project.Dispose();

    // A letter per tab: assets are scenes, contributed documents are fake sources.
    AssetWrapper[] Open(string kinds)
    {
        var tabs = kinds.Select((kind, index) =>
            Workspace.Open(project.Source($"{index}.{(kind == 'a' ? "prefab" : "fake")}").Path)!).ToArray();
        Workspace.Activated += activated.Add;
        return tabs;
    }

    void Close(AssetWrapper tab)
    {
        activated.Clear();
        Workspace.Close(tab);
        Assert.Same(Workspace.Active?.Asset, project.Assets.ActiveAsset);
    }

    /// <summary>The replacement is the tab used before, activated once, whatever the kinds of the tabs.</summary>
    [Theory]
    [InlineData("aaa")]
    [InlineData("ccc")]
    [InlineData("aca")]
    [InlineData("cac")]
    public void ClosingReturnsToThePreviouslyUsedTab(string kinds)
    {
        var tabs = Open(kinds);
        Workspace.Activate(tabs[1]);
        Workspace.Activate(tabs[0]);

        Close(tabs[0]);
        Assert.Equal([tabs[1]], activated);

        Workspace.Activate(tabs[2]);
        Close(tabs[2]);
        Assert.Equal([tabs[1]], activated);

        Close(tabs[1]);
        Assert.Equal([null], activated);
        Assert.Empty(Workspace.Documents);
    }

    /// <summary>Closing a tab behind the active one activates nothing, even when nothing is active.</summary>
    [Theory]
    [InlineData("aaa")]
    [InlineData("cac")]
    public void ClosingABackgroundTabActivatesNothing(string kinds)
    {
        var tabs = Open(kinds);

        Close(tabs[0]);
        Assert.Empty(activated);
        Assert.Same(tabs[2], Workspace.Active);

        project.Assets.ActivateAsset(null);
        activated.Clear();
        Workspace.Close(tabs[1]);
        Assert.Empty(activated);
    }

    /// <summary>An asset closed straight on the asset manager is replaced the same way.</summary>
    [Fact]
    public void ClosingTheAssetItselfReturnsToThePreviouslyUsedTab()
    {
        var tabs = Open("acaa");
        Workspace.Activate(tabs[1]);
        Workspace.Activate(tabs[2]);
        activated.Clear();

        project.Assets.CloseAsset(tabs[2].Asset!);

        Assert.Equal([tabs[1]], activated);
        Assert.Null(project.Assets.ActiveAsset);
    }

    /// <summary>Reloading the active asset is not using another tab.</summary>
    [Fact]
    public void ReloadingKeepsTheOrderOfUse()
    {
        var tabs = Open("aaa");
        Workspace.Activate(tabs[0]);
        Workspace.Activate(tabs[1]);

        Workspace.ReloadAsset(tabs[1]);
        Close(tabs[1]);

        Assert.Equal([tabs[0]], activated);
    }

    /// <summary>Closing everything only reports that nothing is active.</summary>
    [Theory]
    [InlineData("aaa")]
    [InlineData("aac")]
    [InlineData("cca")]
    public void ClosingEveryTabActivatesNone(string kinds)
    {
        Open(kinds);

        Workspace.CloseAll();

        Assert.Equal([null], activated);
        Assert.Null(project.Assets.ActiveAsset);
    }

    /// <summary>
    /// The asset manager, the workspace and Gaya's documents name the same document after every close.
    /// </summary>
    [Fact]
    public void TheBridgeAgreesWithTheWorkspace()
    {
        var tabs = Open("acac");
        var documents = new DocumentService();
        using var bridge = new DocumentWorkspaceBridge(Workspace, documents);
        Workspace.Activate(tabs[1]);
        Workspace.Activate(tabs[0]);
        var switched = new List<string?>();
        documents.ActiveChanged += document => switched.Add(document?.Id);

        foreach (var (closing, next) in new[] { (0, 1), (1, 3), (3, 2) })
        {
            switched.Clear();
            Close(tabs[closing]);
            Assert.Equal([tabs[next].Id], switched);
            Assert.Equal(tabs[next].Id, documents.Active?.Id);
        }

        Close(tabs[2]);
        Assert.Null(documents.Active);
    }
}

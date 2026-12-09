namespace Turian.Tests;

/// <summary>An open scene is rebuilt against the new user assembly, and keeps its unsaved edits.</summary>
[Collection(SerialTests.Name)]
public sealed class SceneRebindAfterSwapTests
{
    /// <summary>The rebuilt hierarchy is a new instance with the same components and the unsaved edit.</summary>
    [Fact]
    public void RebindKeepsUnsavedEditsAndRebuildsTheHierarchy()
    {
        var assets = new AssetManager();
        var database = new AssetDatabase();
        var tree = new SceneTreeController(assets, new SettingsService(), null!,
            Substitute.For<IAssetLoader>(), Substitute.For<ISceneManager>(), database);
        var assetId = Guid.NewGuid();
        var root = new Node { Name = "Scene" };
        var light = new Node { Name = "light", Parent = root };
        light.AddComponent(new MissingComponent { UnresolvedTypeId = Guid.NewGuid() });
        root.Children.Add(light);
        var roots = (Dictionary<Guid, Node>)typeof(SceneTreeController)
            .GetField("loadedSceneRoots", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tree)!;
        roots[assetId] = root;
        light.Name = "edited light";

        Node? rebuiltFrom = null;
        tree.SceneRebuilt += (_, previous, _) => rebuiltFrom = previous;
        tree.RebindLoadedScenes();

        var rebuilt = tree.FindSceneRoot(assetId);
        Assert.NotNull(rebuilt);
        Assert.NotSame(root, rebuilt);
        Assert.Same(root, rebuiltFrom);
        var child = Assert.Single(rebuilt.Children);
        Assert.Equal("edited light", child.Name);
        Assert.IsType<MissingComponent>(Assert.Single(child.Components));
    }
}

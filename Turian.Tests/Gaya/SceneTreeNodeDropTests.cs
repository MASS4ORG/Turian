namespace Turian.Tests;

/// <summary>Checks hierarchy drop destinations through the scene tree panel.</summary>
public sealed class SceneTreeNodeDropTests
{
    /// <summary>Row edges place dragged nodes at the visible hierarchy boundary.</summary>
    [Theory]
    [InlineData("parent", true, 0.9f, true, false, false)]
    [InlineData("root", true, 0.9f, true, false, false)]
    [InlineData("parent", false, 0.9f, false, false, false)]
    [InlineData("child", true, 0.1f, true, false, false)]
    [InlineData("parent", true, 0.9f, true, true, false)]
    [InlineData("parent", false, 0.9f, false, false, true)]
    public void RowEdgeMovesSelectionToVisibleBoundary(string target, bool expanded, float position,
        bool firstChild, bool multiple, bool searching)
    {
        var assets = new AssetManager();
        var loader = Substitute.For<IAssetLoader>();
        var database = new AssetDatabase();
        var settings = new SettingsService();
        var tree = new SceneTreeController(assets, settings, null!, loader,
            Substitute.For<ISceneManager>(), database);
        var selection = new NodeInspectorController(assets);
        using var undo = new UndoService(tree, selection, assets, loader);
        var root = new Node { Name = "root" };
        var parent = new Node { Name = "parent", Parent = root };
        var child = new Node { Name = "child", Parent = parent };
        var moved = new Node { Name = "moved", Parent = root };
        var other = new Node { Name = "other", Parent = root };
        root.Children.Add(parent);
        root.Children.Add(moved);
        root.Children.Add(other);
        parent.Children.Add(child);
        typeof(SceneTreeController).GetField("sceneRoot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(tree, root);
        using var panel = new SceneTreePanel(tree, selection, assets, null!, null!, settings, undo,
            null!, null!, null!, database);
        if (searching)
        {
            typeof(SceneTreePanel).GetField("frameSearch", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(panel, "parent");
        }
        var state = (TreeViewState)typeof(SceneTreePanel)
            .GetField(searching ? "searchState" : "state", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(panel)!;
        state.SetExpanded(target, expanded);
        selection.SelectMany(multiple ? [moved, other] : [moved]);
        var node = target switch { "root" => root, "child" => child, _ => parent };
        var depth = target switch { "root" => 0, "child" => 2, _ => 1 };
        var item = new TreeItem(target, target, depth, node.Children.Count > 0, Tag: node);
        typeof(SceneTreePanel).GetMethod("Drop", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(panel, [item, new ReferenceDragPayload(moved.Id, moved.Name), position]);
        var expectedParent = firstChild && target != "root" ? parent : root;
        Assert.Same(expectedParent, moved.Parent);
        Assert.Same(moved, expectedParent.Children[firstChild ? 0 : 1]);
        if (multiple)
        {
            Assert.Same(other, expectedParent.Children[1]);
        }
    }
}

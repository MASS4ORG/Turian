namespace Turian.Tests;

/// <summary>Drops models and prefabs on Scene Tree rows, and checks the older drops still work.</summary>
[Collection(SerialTests.Name)]
public sealed class SceneTreeAssetDropTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    static readonly MethodInfo canDrop = typeof(SceneTreePanel).GetMethod("CanDrop", BindingFlags.Instance | BindingFlags.NonPublic)!;
    static readonly MethodInfo drop = typeof(SceneTreePanel).GetMethod("Drop", BindingFlags.Instance | BindingFlags.NonPublic)!;

    static TreeItem RowOf(Func<List<TreeItem>> rows, Node node) => rows().Single(row => ReferenceEquals(row.Tag, node));

    static bool Offers(SceneViewportAssetDropTests.Harness h, object payload) => (bool)canDrop.Invoke(h.TreePanel, [payload])!;

    static void Drop(SceneViewportAssetDropTests.Harness h, TreeItem row, object payload)
    {
        drop.Invoke(h.TreePanel, [row, payload, 0.5f]);
        h.SceneTreeFrame();
    }

    static Node Crate(SceneViewportAssetDropTests.Harness h)
    {
        var node = new Node { Name = "Crate", Position = new Vector3(10f, 3f, 7f), Scale = new Vector3(2f) };
        node.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(h.BoxId) });
        return node;
    }

    /// <summary>Entries land as the last children in payload order at their saved transforms, as one undo step, selected.</summary>
    [Fact]
    public void DropOnARowAddsEachEntryAsALastChild()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var rows = h.OpenSceneTree();
        var crate = h.AddPrefab("Crate", Crate(h));
        h.Floor.Children.Add(new Node { Name = "Existing" });

        Drop(h, RowOf(rows, h.Floor), SceneViewportAssetDropTests.Harness.Payload(crate, h.BoxEntry, h.BoxEntry));

        Assert.Equal(["Existing", "Crate", "Box", "Box 1"], h.Floor.Children.Select(static child => child.Name));
        Assert.Equal(new Vector3(10f, 3f, 7f), h.Floor.Children[1].Transform.Position);
        Assert.Equal(new Vector3(2f), h.Floor.Children[1].Transform.Scale);
        Assert.NotNull(h.Floor.Children[1].PrefabInstance);
        Assert.Equal(h.Floor.Children.Skip(1), h.Inspector.SelectedNodes);
        Assert.True(h.Scene.IsModified);
        Assert.Contains(rows(), row => ReferenceEquals(row.Tag, h.Floor.Children[3]));

        h.Undo.Undo();

        Assert.Equal(["Existing"], h.Floor.Children.Select(static child => child.Name));
    }

    /// <summary>Dropping on the scene root row adds to the root.</summary>
    [Fact]
    public void DropOnTheRootRowAddsToTheRoot()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var rows = h.OpenSceneTree();

        Drop(h, RowOf(rows, h.Root), SceneViewportAssetDropTests.Harness.Payload(h.BoxEntry));

        Assert.Equal("Box", h.Root.Children[^1].Name);
        Assert.Equal("Place Model", h.Undo.UndoLabel);
    }

    /// <summary>A locked row, a cyclic prefab and a payload with no model or prefab change nothing.</summary>
    [Fact]
    public void LockedRowsCyclicPrefabsAndOtherAssetsAreRefused()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var rows = h.OpenSceneTree();
        var open = h.AddPrefab("Open", Crate(h));
        typeof(SceneTreeController).GetProperty(nameof(SceneTreeController.CurrentAsset))!.SetValue(h.Tree, open.AssetMetadata);
        var holder = new Node { Name = "Holder" };
        ModelPlacement.CreatePrefabNode(h.Database, open.AssetMetadata!.Id, "Open")!.Parent = holder;
        var cyclic = h.AddPrefab("Holder", holder);

        Assert.False(Offers(h, SceneViewportAssetDropTests.Harness.Payload(cyclic)));
        Assert.False(Offers(h, SceneViewportAssetDropTests.Harness.Payload(h.TextureEntry)));
        Drop(h, RowOf(rows, h.Floor), SceneViewportAssetDropTests.Harness.Payload(cyclic));
        var view = (SceneViewSettings)typeof(SceneTreePanel).GetField("view", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(h.TreePanel)!;
        view.SetLocked(h.Floor, true);
        Assert.True(Offers(h, SceneViewportAssetDropTests.Harness.Payload(h.BoxEntry)));
        Drop(h, RowOf(rows, h.Floor), SceneViewportAssetDropTests.Harness.Payload(h.BoxEntry));

        Assert.Empty(h.Floor.Children);
        Assert.False(h.Undo.CanUndo);
        Assert.False(h.Scene.IsModified);
    }

    /// <summary>Dragging a node row on another still moves it, and a script dropped on a row still adds its component.</summary>
    [Fact]
    public void ReparentAndScriptDropsStillWork()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var rows = h.OpenSceneTree();
        var light = h.Root.Children.Single(static child => child.Name == "Light");

        Drop(h, RowOf(rows, h.Floor), new ReferenceDragPayload(light.Id, light.Name));
        Assert.Same(h.Floor, light.Parent);

        Drop(h, RowOf(rows, h.Floor), new ScriptDragPayload(typeof(LightComponent), "Light"));
        Assert.NotNull(h.Floor.GetComponent<LightComponent>());
    }
}

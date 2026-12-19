namespace Turian.Tests;

/// <summary>Drops prefab assets, user files and imported ones, into the viewport the way models are dropped.</summary>
public sealed partial class SceneViewportAssetDropTests
{
    static readonly Quaternion crateYaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4f);

    /// <summary>Counts how often a prefab's script woke up, which a preview must never do.</summary>
    [TypeId("c1b0f2a0-0000-4000-8000-0000000000a1")]
    internal sealed class AwakeProbe : Component
    {
        public static int Awakes { get; set; }

        public override void OnAwake() => Awakes++;
    }

    // A crate saved far from the origin, scaled and turned, so none of that may leak into where it lands.
    static Node Crate(Harness h, string name = "Crate")
    {
        var node = new Node
        {
            Name = name,
            Position = new Vector3(10f, 3f, 7f),
            Scale = new Vector3(2f),
            Orientation = crateYaw,
        };
        node.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(h.BoxId) });
        return node;
    }

    static Guid IdOf(AssetEntry entry) => entry.AssetMetadata!.Id;

    static void OpenAs(Harness h, AssetEntry entry) => typeof(SceneTreeController).GetProperty(nameof(SceneTreeController.CurrentAsset))!
        .SetValue(h.Tree, entry.AssetMetadata);

    static Node Linked(Harness h, AssetEntry entry, string name) =>
        ModelPlacement.CreatePrefabNode(h.Database, IdOf(entry), name)!;

    /// <summary>A dropped prefab is a linked instance resting on the surface, whatever position it was saved at.</summary>
    [Fact]
    public void PrefabDropRestsOnTheSurfaceKeepingRotationAndScale()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var crate = h.AddPrefab("Crate", Crate(h));
        h.DragOnto(crate, aimAtFloor);

        var node = Assert.Single(h.Floor.Children);
        Assert.Equal("Crate", node.Name);
        Assert.Equal(IdOf(crate), node.PrefabInstance!.Source.AssetId);
        var global = node.GlobalTransform;
        AssertNear(new Vector3(2f), global.Scale);
        var expected = Quaternion.Normalize(Harness.FloorOrientation * crateYaw);
        Assert.True(MathF.Abs(Quaternion.Dot(expected, global.Orientation)) > 0.9999f);
        AssertNear(h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal), global.Position - (global.Up * 0.5f));
        Assert.Same(node, h.Inspector.SelectedNode);
        Assert.True(h.Scene.IsModified);
        Assert.Equal("Place Prefab", h.Undo.UndoLabel);
        Assert.Null(h.Viewer.PreviewRoot);
    }

    /// <summary>Two drops of one prefab share no id, and undo then redo brings the last one back unchanged.</summary>
    [Fact]
    public void TwoDropsHaveDistinctIdsAndUndoRedoRestores()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var crate = h.AddPrefab("Crate", Crate(h));
        h.DragOnto(crate, aimAtFloor);
        h.DragOnto(crate, aimAtGround);
        var first = Assert.Single(h.Floor.Children);
        var second = Assert.Single(h.Root.Children, child => child.Name == "Crate");
        var ids = new[] { first, second }.SelectMany(static node => IdsOf(node)).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        var position = second.Transform.Position;

        h.Undo.Undo();
        Assert.DoesNotContain(h.Root.Children, child => child.Name == "Crate");
        h.Undo.Redo();
        h.Frame();

        var restored = Assert.Single(h.Root.Children, child => child.Name == "Crate");
        AssertNear(position, restored.Transform.Position);
        Assert.Equal(second.Id, restored.Id);
    }

    /// <summary>A prefab with nothing drawn lands on the hit point and lights the preview while hovering.</summary>
    [Fact]
    public void LightOnlyPrefabLandsOnTheHitPoint()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var lamp = new Node { Name = "Lamp", Position = new Vector3(5f, 0f, 5f) };
        lamp.AddComponent(LightComponent.CreatePointLight(10f, Vector4.One));
        var entry = h.AddPrefab("Lamp", lamp);

        h.BeginDrag(entry);
        h.Move(aimAtFloor);
        Assert.NotNull(h.Viewer.PreviewRoot!.Children[0].GetComponent<LightComponent>());
        h.Release();

        var node = Assert.Single(h.Floor.Children);
        AssertNear(h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal), node.GlobalTransform.Position);
    }

    /// <summary>Nested and variant prefabs expand fully, and the placed nodes keep their links.</summary>
    [Fact]
    public void NestedAndVariantPrefabsExpand()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var inner = h.AddPrefab("Inner", Crate(h, "Inner"));
        var holder = new Node { Name = "Holder" };
        Linked(h, inner, "Inner").Parent = holder;
        var outer = h.AddPrefab("Holder", holder);
        var variant = h.AddPrefab("Variant", Linked(h, inner, "Variant"));

        h.DragOnto(outer, aimAtFloor);
        h.DragOnto(variant, aimAtGround);

        var nested = Assert.Single(h.Floor.Children);
        var child = Assert.Single(nested.Children);
        Assert.Equal(IdOf(inner), child.PrefabInstance!.Source.AssetId);
        Assert.NotNull(child.GetComponent<ModelComponent>());
        var placed = Assert.Single(h.Root.Children, node => node.Name == "Variant");
        Assert.Equal(IdOf(variant), placed.PrefabInstance!.Source.AssetId);
        Assert.NotNull(placed.GetComponent<ModelComponent>());
    }

    /// <summary>An imported model's own prefab drops like any prefab, named after the model file.</summary>
    [Fact]
    public void ImportedPrefabDrops()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var prefabId = AssetIdFactory.Derive(IdOf(h.StatueEntry), "prefab");
        var entry = new AssetEntry(h.StatueEntry.AbsolutePath, false, new Prefab { Id = prefabId }, null);

        h.DragOnto(entry, aimAtFloor);

        var node = Assert.Single(h.Floor.Children);
        Assert.Equal("Statue", node.Name);
        Assert.Equal(prefabId, node.PrefabInstance!.Source.AssetId);
    }

    /// <summary>A prefab that is the open scene, holds it or holds a prefab that does is refused; the rest of a payload is placed.</summary>
    [Fact]
    public void CyclicPrefabsAreRefusedAndTheRestIsPlaced()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var open = h.AddPrefab("Open", Crate(h, "Open"));
        var holder = new Node { Name = "Holder" };
        Linked(h, open, "Open").Parent = holder;
        var direct = h.AddPrefab("Direct", holder);
        var wrapper = new Node { Name = "Wrapper" };
        Linked(h, direct, "Direct").Parent = wrapper;
        var nested = h.AddPrefab("Nested", wrapper);
        var fine = h.AddPrefab("Fine", Crate(h, "Fine"));
        OpenAs(h, open);

        Assert.False(h.CanAccept(Harness.Payload(open)));
        Assert.False(h.CanAccept(Harness.Payload(direct)));
        Assert.False(h.CanAccept(Harness.Payload(nested)));
        h.BeginDrag(nested);
        h.Move(aimAtFloor);
        Assert.Null(h.Viewer.PreviewRoot);
        h.Release();
        AssertUntouched(h);

        h.BeginDrag(Harness.Payload(h.BoxEntry, direct, fine));
        h.Move(aimAtFloor);
        h.Release();

        Assert.Equal(["Box", "Fine"], h.Floor.Children.Select(static child => child.Name));
        Assert.Equal("Place Assets", h.Undo.UndoLabel);
    }

    /// <summary>The preview runs no script and is destroyed once the drag ends; the placed node is complete.</summary>
    [Fact]
    public void PreviewRunsNoScriptsAndIsDiscarded()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var content = Crate(h);
        content.AddComponent(new AwakeProbe());
        var entry = h.AddPrefab("Scripted", content);
        AwakeProbe.Awakes = 0;

        h.BeginDrag(entry);
        h.Move(aimAtFloor);
        var preview = h.Viewer.PreviewRoot!;
        Assert.Equal(0, AwakeProbe.Awakes);
        Assert.Null(preview.Children[0].GetComponent<AwakeProbe>());
        Assert.NotNull(preview.Children[0].GetComponent<ModelComponent>());
        h.Release();

        Assert.True(preview.IsDestroyed);
        Assert.NotNull(Assert.Single(h.Floor.Children).GetComponent<AwakeProbe>());
        Assert.Equal(1, AwakeProbe.Awakes);
    }

    /// <summary>A scene saved with a dropped prefab loads it back with the same node and link.</summary>
    [Fact]
    public void SavedSceneReloadsTheDroppedPrefab()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var crate = h.AddPrefab("Crate", Crate(h));
        h.DragOnto(crate, aimAtFloor);
        var placed = h.Floor.Children.Single();
        string? Load(Guid id) => PrefabInstances.ReadPrefabJson(h.Database, id);

        var json = PrefabAuthoring.Serialize(h.Root, Load);
        var reloaded = Serializer.LoadData<Node>(PrefabInstances.Expand(json, Load))!;

        var node = Assert.Single(reloaded.Children.Single(static child => child.Name == "Floor").Children);
        Assert.Equal(placed.Id, node.Id);
        Assert.Equal(IdOf(crate), node.PrefabInstance!.Source.AssetId);
        Assert.NotNull(node.GetComponent<ModelComponent>());
        AssertNear(placed.Transform.Position, node.Transform.Position);
    }
}

namespace Turian.Tests;

/// <summary>Drops a model whose file carries node transforms, which the drop must keep in place.</summary>
public sealed partial class SceneViewportAssetDropTests
{
    // A root scaled to a hundredth and turned -90 degrees about X, over a child that holds the mesh.
    const string StatueSceneGraph = """
        "nodes":[
          {"name":"Rig","scale":[0.01,0.01,0.01],"rotation":[-0.70710678,0,0,0.70710678],"children":[1]},
          {"name":"Body","mesh":0}],
        "scenes":[{"nodes":[0]}]
        """;

    static readonly Quaternion fileRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);

    // A 100x100x200 slab whose base is the z = 100 face: in the file's frame it hangs away from the origin, and the
    // -90 degree turn about X stands it up with that face at height one.
    static (Vertex[], uint[]) StatueGeometry()
    {
        var teal = new Vector3(0.1f, 0.6f, 0.7f);
        Vertex[] vertices =
        [
            .. from z in new[] { 100f, 300f }
            from y in new[] { -50f, 50f }
            from x in new[] { -50f, 50f }
            let position = new Vector3(x, y, z)
            select new Vertex(position, teal) { Normal = Vector3.Normalize(position) },
        ];
        uint[] indices =
        [
            0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 4, 6, 0, 6, 2,
            1, 3, 7, 1, 7, 5, 2, 6, 7, 2, 7, 3, 0, 1, 5, 0, 5, 4,
        ];
        return (vertices, indices);
    }

    /// <summary>The placed model keeps the file's scale and rotation under the surface's, and its base rests on the hit.</summary>
    [Fact]
    public void DropKeepsTheFilesNodeTransformsAndRestsItsBaseOnTheSurface()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.DragOnto(h.StatueEntry, aimAtFloor);

        var node = Assert.Single(h.Floor.Children);
        Assert.Equal("Statue", node.Name);
        Assert.NotNull(node.PrefabInstance);
        var component = Assert.Single(node.GetComponentsInChildren<ModelComponent>());
        Assert.Null(component.Model);
        Assert.False(component.Mesh!.IsEmpty);
        AssertNear(Vector3.One, node.GlobalTransform.Scale);
        var global = component.Node!.GlobalTransform;
        AssertNear(new Vector3(0.01f), global.Scale);
        var expected = Quaternion.Normalize(Harness.FloorOrientation * fileRotation);
        Assert.True(MathF.Abs(Quaternion.Dot(expected, global.Orientation)) > 0.9999f,
            $"expected {expected} but was {global.Orientation}");
        var floorPoint = h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal);
        AssertNear(floorPoint, Vector3.Transform(new Vector3(0f, 0f, 100f), global.Matrix4X4()));
        Assert.Same(node, h.Inspector.SelectedNode);
        Assert.Equal("Place Model", h.Undo.UndoLabel);
    }

    /// <summary>Hovering draws the hierarchy at its real size, and it is a link to the model's imported prefab.</summary>
    [Fact]
    public void HoverDrawsTheHierarchyAtItsRealSize()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.Frame();
        var without = h.Pixels();

        h.BeginDrag(h.StatueEntry);
        h.Move(aimAtFloor);

        var preview = Assert.Single(h.Viewer.PreviewRoot!.Children);
        Assert.NotNull(preview.PrefabInstance);
        AssertNear(new Vector3(0.01f), preview.GetComponentsInChildren<ModelComponent>().Single().Node!.GlobalTransform.Scale);
        Assert.NotEqual(without, h.Pixels());
        Assert.Empty(h.Floor.Children);
    }

    /// <summary>Two drops of the same model share no node or component id, and one undo removes the last of them.</summary>
    [Fact]
    public void DroppingTwiceGivesDistinctIdsAndUndoRemovesOne()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.DragOnto(h.StatueEntry, aimAtFloor);
        h.DragOnto(h.StatueEntry, aimAtGround);

        var first = Assert.Single(h.Floor.Children);
        var second = Assert.Single(h.Root.Children, child => child.Name == "Statue");
        Node[] placed = [first, second];
        var ids = placed.SelectMany(static node => IdsOf(node)).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());

        h.Undo.Undo();

        Assert.Same(first, Assert.Single(h.Floor.Children));
        Assert.DoesNotContain(h.Root.Children, child => child.Name == "Statue");
    }

    static IEnumerable<Guid> IdsOf(Node node) =>
        node.Components.Select(static component => component.Id)
            .Prepend(node.Id)
            .Concat(node.Children.SelectMany(static child => IdsOf(child)));
}

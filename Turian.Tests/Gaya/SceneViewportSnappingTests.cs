namespace Turian.Tests;

/// <summary>
/// Drives the real two-pass Scene viewport through the snapping features: the drop options, the Ctrl inversion,
/// Snap to Floor, Ctrl+Shift surface dragging and vertex snapping, and checks each one undoes as a single step.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class SceneViewportSnappingTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    static readonly Vector2 aimAtFloor = new(480f, 270f);
    static readonly Vector2 aimAtGround = new(480f, 500f);
    static readonly Vector2 aimNearGround = new(530f, 490f);
    static readonly Vector2 aimAtOtherGround = new(760f, 480f);
    const float half = 0.25f;

    /// <summary>With surface snapping off the drop ignores the floor: it stands on the ground under the root.</summary>
    [Fact]
    public void DropWithoutSurfaceSnapIgnoresGeometry()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        h.View.Tools.SurfaceSnap = false;

        h.DragOnto(h.BoxEntry, aimAtFloor);

        var node = Assert.Single(h.Root.Children, child => child.Name == h.BoxName);
        Assert.Empty(h.Floor.Children);
        AssertNear(Vector3.UnitY, node.GlobalTransform.Up);
        // The aim is level with the horizon, so there is no ground to hit and the model hangs in front of the camera.
        var ray = CameraMath.ScreenPointToRay(h.Viewer.Camera, aimAtFloor, new Vector2(h.Viewer.Width, h.Viewer.Height))!.Value;
        var offset = SceneViewportAssetDropTests.Harness.BaseOf(node) - ray.Origin;
        Assert.True(Vector3.Cross(offset, ray.Direction).Length() < 2e-3f);
    }

    /// <summary>Without aligning, the model stays upright on the floor, still resting on the point the pointer hits.</summary>
    [Fact]
    public void DropWithoutAlignStaysUprightOnTheHitPoint()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        h.View.Tools.AlignToSurface = false;

        h.DragOnto(h.BoxEntry, aimAtFloor);

        var node = Assert.Single(h.Floor.Children);
        AssertNear(Vector3.UnitY, node.GlobalTransform.Up);
        AssertNear(h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal), SceneViewportAssetDropTests.Harness.BaseOf(node));
    }

    /// <summary>Without parenting, the model joins the scene root but stays exactly where it was previewed.</summary>
    [Fact]
    public void DropWithoutParentingKeepsTheWorldPlacement()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        h.View.Tools.ParentToSurface = false;

        h.DragOnto(h.BoxEntry, aimAtFloor);

        var node = Assert.Single(h.Root.Children, child => child.Name == h.BoxName);
        Assert.Empty(h.Floor.Children);
        AssertNear(h.FloorNormal, node.GlobalTransform.Up);
        AssertNear(h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal), SceneViewportAssetDropTests.Harness.BaseOf(node));
    }

    /// <summary>On the ground the hit rounds X and Z to the interval; Ctrl turns that off, and turns it on when it is off.</summary>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void DropRoundsToTheIntervalUnlessCtrlInvertsIt(bool snapEnabled, bool ctrl, bool rounded)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        h.View.Tools.SnapEnabled = snapEnabled;
        var keys = Keyboard(h);
        if (ctrl)
        {
            keys.Add(GKey.LeftControl);
        }

        h.DragOnto(h.BoxEntry, aimNearGround);

        var raw = h.PlaneHit(aimNearGround, Vector3.Zero, Vector3.UnitY);
        Assert.True(Vector3.Distance(raw, new Vector3(MathF.Round(raw.X), 0f, MathF.Round(raw.Z))) > 0.05f,
            "the aim must not already be on the grid");
        var placed = SceneViewportAssetDropTests.Harness.BaseOf(h.Inspector.SelectedNode!);
        AssertNear(rounded ? new Vector3(MathF.Round(raw.X), 0f, MathF.Round(raw.Z)) : raw, placed);
    }

    /// <summary>On the tilted floor the rounded point still lies on the floor's plane.</summary>
    [Fact]
    public void DropOnATiltedSurfaceRoundsWithinItsPlane()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        h.View.Tools.SnapEnabled = true;

        h.DragOnto(h.BoxEntry, aimAtFloor);

        var node = Assert.Single(h.Floor.Children);
        var raw = h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal);
        var placed = SceneViewportAssetDropTests.Harness.BaseOf(node);
        Assert.True(MathF.Abs(Vector3.Dot(placed - h.Floor.Position, h.FloorNormal)) < 1e-3f);
        Assert.True(Vector3.Distance(raw, placed) < MathF.Sqrt(3f) * 0.5f + 1e-3f, $"{raw} -> {placed}");
        AssertNear(h.FloorNormal, node.GlobalTransform.Up);
    }

    /// <summary>Holding Ctrl flips snapping live during a handle drag, and releasing it flips it back.</summary>
    [Fact]
    public void CtrlInvertsSnappingWhileDragging()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        h.DragOnto(h.BoxEntry, aimAtGround);
        h.View.Tools.SnapEnabled = true;
        var node = h.Inspector.SelectedNode!;
        var start = node.Position;
        var keys = Keyboard(h);
        var origin = Pixel(h, start);
        var along = Vector2.Normalize(Pixel(h, start + Vector3.UnitX) - origin);
        var unit = Vector2.Distance(Pixel(h, start + Vector3.UnitX), origin);

        Press(h, origin + (along * 70f));
        Assert.True(h.Viewport.Gizmo.IsDragging);
        Assert.Equal(TransformGizmoAxis.X, h.Viewport.Gizmo.Axis);
        Drag(h, origin + (along * (70f + (1.37f * unit))));
        var snapped = node.Position.X - start.X;
        keys.Add(GKey.RightControl);
        Drag(h, origin + (along * (70f + (1.37f * unit))));
        var free = node.Position.X - start.X;
        keys.Clear();
        Drag(h, origin + (along * (70f + (1.37f * unit))));
        var again = node.Position.X - start.X;
        Release(h);

        Assert.True(MathF.Abs(snapped - MathF.Round(snapped)) < 1e-3f, $"snapped to {snapped}");
        Assert.True(MathF.Abs(free - MathF.Round(free)) > 0.02f, $"free at {free}");
        Assert.Equal(snapped, again, 1e-4f);
    }

    /// <summary>End drops each unlocked selected node onto the tilted floor, as one undo step that restores the transforms.</summary>
    [Fact]
    public void SnapToFloorRestsOnTheTiltedFloorAsOneUndoStep()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var first = Place(h, aimAtGround, new Vector3(0.2f, 6f, 3f));
        var second = Place(h, aimAtOtherGround, new Vector3(-0.6f, 9f, 3.4f));
        var locked = Place(h, aimAtOtherGround, new Vector3(1.2f, 7f, 2.6f));
        h.View.View.SetLocked(locked, true);
        h.Inspector.SelectMany([first, second, locked]);
        h.Frame();
        var before = new[] { first, second, locked }.Select(static node => node.Transform).ToArray();
        h.Undo.Flush();

        h.Viewport.SnapToFloor();
        h.Frame();

        foreach (var node in new[] { first, second })
        {
            var position = node.GlobalTransform.Position;
            var expected = FloorHeightUnder(h, position.X, position.Z);
            Assert.True(MathF.Abs(position.Y - half - expected) < 1e-3f, $"{node.Name} at {position.Y} over {expected}");
        }

        Assert.Equal(before[2], locked.Transform);
        AssertNear(Vector3.UnitY, first.GlobalTransform.Up);
        Assert.Equal("Snap to Floor", h.Undo.UndoLabel);

        h.Undo.Undo();

        Assert.Equal(before[0], first.Transform);
        Assert.Equal(before[1], second.Transform);
        Assert.Equal(before[2], locked.Transform);
        Assert.Equal("Place Model", h.Undo.UndoLabel);
    }

    /// <summary>Above nothing the node lands on the ground plane, and an already resting node does not move.</summary>
    [Fact]
    public void SnapToFloorFallsToTheGroundAndLeavesRestingNodes()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var lost = Place(h, aimAtGround, new Vector3(40f, 5f, 40f));
        h.Inspector.Select(lost);
        h.Frame();

        h.Viewport.SnapToFloor();

        AssertNear(new Vector3(40f, half, 40f), lost.GlobalTransform.Position);
        h.Undo.Flush();
        h.Viewport.SnapToFloor();
        h.Frame();
        AssertNear(new Vector3(40f, half, 40f), lost.GlobalTransform.Position);

        h.Undo.Undo();

        AssertNear(new Vector3(40f, 5f, 40f), lost.GlobalTransform.Position);
        Assert.Equal("Place Model", h.Undo.UndoLabel);
    }

    /// <summary>Ctrl+Shift dragging the centre handle lays the node on the floor under the pointer, aligned to it.</summary>
    [Fact]
    public void CtrlShiftDragFollowsTheSurfaceAsOneUndoStep()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        h.DragOnto(h.BoxEntry, aimAtGround);
        var node = h.Inspector.SelectedNode!;
        var start = node.Transform;
        var keys = Keyboard(h);
        keys.UnionWith([GKey.LeftControl, GKey.LeftShift]);

        Press(h, Pixel(h, node.GlobalTransform.Position));
        Assert.True(h.Viewport.Gizmo.IsDragging);
        Drag(h, aimAtFloor);

        AssertNear(h.FloorNormal, node.GlobalTransform.Up);
        AssertNear(h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal),
            SceneViewportAssetDropTests.Harness.BaseOf(node));

        keys.Clear();
        Drag(h, aimAtGround + new Vector2(30f, 0f));
        AssertNear(Vector3.UnitY, node.GlobalTransform.Up);
        Assert.True(Vector3.Distance(node.GlobalTransform.Position, start.Position) > 0.05f);

        keys.UnionWith([GKey.LeftControl, GKey.LeftShift]);
        Drag(h, aimAtFloor);
        AssertNear(h.FloorNormal, node.GlobalTransform.Up);
        Release(h);

        Assert.Same(h.Root, node.Parent);
        h.Undo.Undo();
        Assert.Equal(start, node.Transform);
        Assert.Equal("Place Model", h.Undo.UndoLabel);
    }

    /// <summary>Without aligning, the node stays upright but still rests on the surface.</summary>
    [Fact]
    public void CtrlShiftDragHonoursTheSurfaceOptions()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        h.DragOnto(h.BoxEntry, aimAtGround);
        var node = h.Inspector.SelectedNode!;
        var keys = Keyboard(h);
        keys.UnionWith([GKey.LeftControl, GKey.LeftShift]);
        h.View.Tools.AlignToSurface = false;

        Press(h, Pixel(h, node.GlobalTransform.Position));
        Drag(h, aimAtFloor);

        AssertNear(Vector3.UnitY, node.GlobalTransform.Up);
        AssertNear(h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal), node.GlobalTransform.Position
            - (Vector3.UnitY * half));
        Release(h);
    }

    /// <summary>Holding V highlights a vertex of the selection, and a drag lands it on the nearest vertex of another object.</summary>
    [Fact]
    public void VertexDragLandsOnAnotherObjectsVertexAsOneUndoStep()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var mover = Place(h, aimAtGround);
        var target = Place(h, aimAtOtherGround);
        h.Inspector.Select(mover);
        h.Frame();
        var start = mover.Transform;
        var keys = Keyboard(h);
        keys.Add(GKey.V);
        var corner = mover.GlobalTransform.Position + new Vector3(half, half, half);

        Hover(h, Pixel(h, corner));
        var source = Assert.NotNull(Marked(h, "vertexHover"));
        Assert.Same(mover, source.Node);
        Assert.True(Vector3.Distance(source.World, mover.GlobalTransform.Position) > half);

        Press(h, Pixel(h, corner));
        Assert.True(h.Viewport.Gizmo.IsDragging);
        var targetCorners = Corners(target.GlobalTransform.Position).ToArray();
        var aim = Pixel(h, targetCorners[5]) + new Vector2(2f, 2f);
        Drag(h, aim);

        var wanted = targetCorners.MinBy(world => Vector2.Distance(Pixel(h, world), aim));
        var moved = source.World + (mover.GlobalTransform.Position - start.Position);
        AssertNear(wanted, moved);
        Assert.NotNull(Marked(h, "vertexTarget"));

        Drag(h, new Vector2(300f, 300f));
        Assert.Null(Marked(h, "vertexTarget"));
        Assert.True(Vector3.Distance(source.World + (mover.GlobalTransform.Position - start.Position), wanted) > 0.05f);

        Drag(h, aim);
        keys.Clear();
        Drag(h, aim + new Vector2(60f, 0f));
        Assert.True(Vector3.Distance(source.World + (mover.GlobalTransform.Position - start.Position), wanted) > 0.01f);
        keys.Add(GKey.V);
        Drag(h, aim);
        Release(h);

        AssertNear(wanted, source.World + (mover.GlobalTransform.Position - start.Position));
        h.Undo.Undo();
        Assert.Equal(start, mover.Transform);
        Assert.Equal("Place Model", h.Undo.UndoLabel);
    }

    /// <summary>The vertex key does nothing without a selection or the Move tool, and a locked node cannot be dragged by it.</summary>
    [Fact]
    public void VertexKeyNeedsASelectionTheMoveToolAndAnUnlockedNode()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var mover = Place(h, aimAtGround);
        var corner = mover.GlobalTransform.Position + new Vector3(half, half, half);
        var keys = Keyboard(h);
        keys.Add(GKey.V);
        h.Inspector.SelectNode(null);
        h.Frame();

        Hover(h, Pixel(h, corner));
        Assert.Null(Marked(h, "vertexHover"));

        h.Inspector.Select(mover);
        h.Viewport.Gizmo.Mode = TransformGizmoMode.Rotate;
        Hover(h, Pixel(h, corner));
        Assert.Null(Marked(h, "vertexHover"));

        h.Viewport.Gizmo.Mode = TransformGizmoMode.Translate;
        h.View.View.SetLocked(mover, true);
        var start = mover.Transform;
        Press(h, Pixel(h, corner));
        Drag(h, aimAtOtherGround);
        Release(h);

        Assert.False(h.Viewport.Gizmo.IsDragging);
        Assert.Equal(start, mover.Transform);
    }

    /// <summary>The new commands have their own scene-scoped bindings, and V is held, never fired, so nothing else owns it.</summary>
    [Fact]
    public void CommandsHaveNonConflictingSceneBindings()
    {
        var shortcuts = new ShortcutService(NullLogger.Instance);
        var context = Substitute.For<IPluginContext>();
        context.Shortcuts.Returns(shortcuts);
        PanelCommands.Register(context);

        string Binding(string id) => shortcuts.Entries.Single(entry => entry.CommandId == id).Default.Display;
        Assert.Equal("End", Binding("gaya.turian.viewport.snapToFloor"));
        Assert.Equal("Y", Binding("gaya.turian.viewport.toggleSnapping"));
        Assert.Equal("Shift+Y", Binding("gaya.turian.viewport.toggleSurfaceSnapping"));
        var vertex = shortcuts.Entries.Single(entry => entry.CommandId == SceneNavigationBindings.VertexSnapCommandId);
        Assert.True(vertex.Default.IsContinuous);
        Assert.Equal("V", vertex.Default.Display);
        Assert.Equal(GayaPlugin.ViewportPanelId, vertex.Default.Context);
        Assert.Empty(shortcuts.Conflicts);
        Assert.All(new[] { "snapToFloor", "toggleSnapping", "toggleSurfaceSnapping" },
            id => Assert.Equal(GayaPlugin.ViewportPanelId,
                shortcuts.Entries.Single(entry => entry.CommandId == "gaya.turian.viewport." + id).Default.Context));
    }

    /// <summary>The toggles flip their settings and tell the settings store.</summary>
    [Fact]
    public void TogglesFlipTheirSettings()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new SceneViewportAssetDropTests.Harness(fixture);
        var store = Substitute.For<IEditorSettings>();
        h.View.Store = store;

        h.Viewport.ToggleSnapping();
        h.Viewport.ToggleSurfaceSnapping();

        Assert.True(h.View.Tools.SnapEnabled);
        Assert.False(h.View.Tools.SurfaceSnap);
        store.Received(2).NotifyChanged("gaya.turian.sceneTransform");
    }

    static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 2e-3f, $"expected {expected} but was {actual}");

    static HashSet<GKey> Keyboard(SceneViewportAssetDropTests.Harness h)
    {
        var down = new HashSet<GKey>();
        h.Input.IsKeyDown(Arg.Any<GKey>()).Returns(call => down.Contains(call.Arg<GKey>()));
        return down;
    }

    static Vector2 Pixel(SceneViewportAssetDropTests.Harness h, Vector3 world) =>
        (h.Viewer.Camera.Project(world) + Vector2.One) * 0.5f * new Vector2(h.Viewer.Width, h.Viewer.Height);

    static IEnumerable<Vector3> Corners(Vector3 centre) =>
        from z in new[] { -half, half }
        from y in new[] { -half, half }
        from x in new[] { -half, half }
        select centre + new Vector3(x, y, z);

    /// <summary>Drops a box at a pixel, then puts it at a world position when given one.</summary>
    static Node Place(SceneViewportAssetDropTests.Harness h, Vector2 pixel, Vector3? position = null)
    {
        h.DragOnto(h.BoxEntry, pixel);
        var node = h.Inspector.SelectedNode!;
        if (position is { } where)
        {
            node.GlobalTransform = node.GlobalTransform with { Position = where };
        }

        h.Undo.Flush();
        return node;
    }

    // The height of the tilted floor's plane at a ground position, taking the highest of the box's footprint.
    static float FloorHeightUnder(SceneViewportAssetDropTests.Harness h, float x, float z)
    {
        float PlaneY(float px, float pz) => h.Floor.Position.Y
            - (((h.FloorNormal.X * (px - h.Floor.Position.X)) + (h.FloorNormal.Z * (pz - h.Floor.Position.Z))) / h.FloorNormal.Y);
        return new[] { (x, z), (x - half, z - half), (x + half, z - half), (x - half, z + half), (x + half, z + half) }
            .Max(column => PlaneY(column.Item1, column.Item2));
    }

    static SnapVertex? Marked(SceneViewportAssetDropTests.Harness h, string field) => (SnapVertex?)typeof(SceneViewport)
        .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(h.Viewport);

    static void Hover(SceneViewportAssetDropTests.Harness h, Vector2 pixel)
    {
        h.Input.MousePosition.Returns(pixel);
        h.Frame();
    }

    static void Press(SceneViewportAssetDropTests.Harness h, Vector2 pixel)
    {
        Hover(h, pixel);
        h.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        h.Input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
        h.Frame();
        h.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
    }

    static void Drag(SceneViewportAssetDropTests.Harness h, Vector2 pixel) => Hover(h, pixel);

    static void Release(SceneViewportAssetDropTests.Harness h)
    {
        h.Input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
        h.Frame();
        h.Frame();
    }
}

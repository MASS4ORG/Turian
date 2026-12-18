namespace Turian.Tests;

/// <summary>Checks the Scene view's snapping rules without a GPU: grid rounding, surface poses, floors and vertices.</summary>
public sealed class SceneSnappingTests
{
    static readonly Guid boxId = Guid.NewGuid();
    static readonly Guid floorId = Guid.NewGuid();
    static readonly Vector2 Viewport = new(960, 540);
    const float half = 0.25f;

    // A cube centred on its origin whose single submesh carries its bounds.
    static ModelBuilder Box()
    {
        Vertex[] vertices =
        [
            .. from z in new[] { -half, half }
            from y in new[] { -half, half }
            from x in new[] { -half, half }
            select new Vertex(new Vector3(x, y, z), Vector3.One),
        ];
        uint[] indices =
        [
            0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 4, 6, 0, 6, 2,
            1, 3, 7, 1, 7, 5, 2, 6, 7, 2, 7, 3, 0, 1, 5, 0, 5, 4,
        ];
        return new ModelBuilder
        {
            Vertices = vertices,
            Indices = indices,
            SubMeshes = [new SubMesh(0, 36, Bounds: new Bounds(new Vector3(-half), new Vector3(half)))],
        };
    }

    // A 40x40 quad in the XZ plane facing up.
    static ModelBuilder Floor() => new()
    {
        Vertices =
        [
            new Vertex(new Vector3(-20f, 0f, -20f), Vector3.One),
            new Vertex(new Vector3(20f, 0f, -20f), Vector3.One),
            new Vertex(new Vector3(20f, 0f, 20f), Vector3.One),
            new Vertex(new Vector3(-20f, 0f, 20f), Vector3.One),
        ],
        Indices = [0, 1, 2, 0, 2, 3],
        SubMeshes = [new SubMesh(0, 6, Bounds: new Bounds(new Vector3(-20f, 0f, -20f), new Vector3(20f, 0f, 20f)))],
    };

    static SceneSurfacePicker Picker() => new(static id => id == boxId ? Box() : id == floorId ? Floor() : null);

    static Node Model(Guid id, Node parent, Vector3 position, Quaternion? orientation = null)
    {
        var node = new Node { Name = id == boxId ? "box" : "floor", Position = position, Parent = parent };
        node.Orientation = orientation ?? Quaternion.Identity;
        node.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(id) });
        return node;
    }

    static void AssertNear(Vector3 expected, Vector3 actual, float tolerance = 1e-4f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected} but was {actual}");

    static EditorCamera Camera()
    {
        var camera = new EditorCamera { Position = new Vector3(0, 0, -5), IsOrthographic = true, Frustum = 10 };
        camera.Resize(960, 540);
        return camera;
    }

    static Vector2 PixelOf(EditorCamera camera, Vector3 world) => (camera.Project(world) + Vector2.One) * 0.5f * Viewport;

    /// <summary>On a level plane only X and Z move to the grid; the height of the surface is kept.</summary>
    [Fact]
    public void SnapToGridOnAFlatSurfaceRoundsXAndZ()
    {
        var snapped = ModelPlacement.SnapToGrid(new Vector3(1.3f, 2.4f, -0.6f), Vector3.UnitY, 1f);

        AssertNear(new Vector3(1f, 2.4f, -1f), snapped);
    }

    /// <summary>On a tilted plane the grid point is slid back along the normal, so the snapped point is still on the plane.</summary>
    [Fact]
    public void SnapToGridOnATiltedSurfaceStaysOnItsPlane()
    {
        var normal = Vector3.Normalize(new Vector3(0f, 1f, 1f));
        var point = new Vector3(0.4f, 1.3f, 2.2f);

        var snapped = ModelPlacement.SnapToGrid(point, normal, 0.5f);

        Assert.True(MathF.Abs(Vector3.Dot(snapped - point, normal)) < 1e-4f);
        Assert.NotEqual(point, snapped);
        Assert.True(Vector3.Distance(point, snapped) <= 0.5f * MathF.Sqrt(3f) * 0.5f + 1e-4f);
    }

    /// <summary>An interval of zero leaves the point alone.</summary>
    [Fact]
    public void SnapToGridWithoutAnIntervalKeepsThePoint()
    {
        var point = new Vector3(1.3f, 2.4f, -0.6f);

        Assert.Equal(point, ModelPlacement.SnapToGrid(point, Vector3.UnitY, 0f));
    }

    /// <summary>Without aligning, the model stays upright and its lowest point rests on the hit point.</summary>
    [Fact]
    public void OnSurfaceWithoutAlignKeepsTheModelUprightOnThePoint()
    {
        var bounds = new Bounds(new Vector3(-1f, -0.25f, -1f), new Vector3(1f, 0.25f, 1f));
        var normal = Vector3.Normalize(new Vector3(1f, 1f, 0f));

        var placed = ModelPlacement.OnSurface(new Vector3(2f, 3f, 4f), normal, bounds, align: false);

        AssertNear(Vector3.UnitY, placed.Up);
        AssertNear(new Vector3(2f, 3.25f, 4f), placed.Position);
    }

    /// <summary>A surface pose rests the bounds on the plane, centred on the point, and turns up onto the normal.</summary>
    [Theory]
    [InlineData(0f, 1f, 0f)]
    [InlineData(0.6f, 0.8f, 0f)]
    [InlineData(0f, 0f, -1f)]
    public void SurfaceMovePlacesTheBoundsOnThePlane(float x, float y, float z)
    {
        var normal = new Vector3(x, y, z);
        var point = new Vector3(3f, 1f, -2f);
        var bounds = new Bounds(new Vector3(-0.5f, -0.25f, -0.5f), new Vector3(0.5f, 1.75f, 0.5f));
        var move = new SurfaceMove(Transform.Identity, bounds);

        var pose = move.Place(point, normal, align: true);

        AssertNear(normal, pose.Up);
        var lowest = Corners(bounds).Min(corner => Vector3.Dot(normal, Vector3.Transform(corner, pose.Orientation) + pose.Position - point));
        Assert.True(MathF.Abs(lowest) < 1e-4f, $"the lowest corner is {lowest} off the plane");
        var middle = Vector3.Transform(bounds.Center, pose.Orientation) + pose.Position - point;
        AssertNear(Vector3.Zero, middle - (normal * Vector3.Dot(normal, middle)));
    }

    /// <summary>Without aligning, the orientation is kept and the bounds rest on a level plane at the point.</summary>
    [Fact]
    public void SurfaceMoveWithoutAlignKeepsTheOrientation()
    {
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f);
        var bounds = new Bounds(new Vector3(-1f), new Vector3(1f, 3f, 1f));
        var move = new SurfaceMove(Transform.Identity with { Orientation = turned }, bounds);

        var pose = move.Place(new Vector3(5f, 2f, 5f), Vector3.Normalize(new Vector3(1f, 1f, 0f)), align: false);

        Assert.True(MathF.Abs(Quaternion.Dot(turned, pose.Orientation)) > 0.9999f);
        var lowest = Corners(bounds).Min(corner => (Vector3.Transform(corner, pose.Orientation) + pose.Position).Y);
        Assert.True(MathF.Abs(lowest - 2f) < 1e-4f);
    }

    /// <summary>Moving the frame carries every selected root rigidly with it.</summary>
    [Fact]
    public void MoveFrameCarriesTheSelectionRigidly()
    {
        var first = new Node { Position = Vector3.Zero };
        var second = new Node { Position = new Vector3(2f, 0f, 0f) };
        var gesture = new TransformSelection([first, second], Vector3.Zero, Quaternion.Identity);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);

        gesture.MoveFrame(Transform.Identity, Transform.Identity with { Position = new Vector3(0f, 5f, 0f), Orientation = turn });
        gesture.MoveFrame(Transform.Identity, Transform.Identity with { Position = new Vector3(0f, 5f, 0f), Orientation = turn });

        AssertNear(new Vector3(0f, 5f, 0f), first.GlobalTransform.Position);
        AssertNear(new Vector3(0f, 7f, 0f), second.GlobalTransform.Position);
        AssertNear(Vector3.Transform(Vector3.UnitY, turn), second.GlobalTransform.Up);
    }

    /// <summary>The bounds of a node cover its descendants' models, in world space or in another frame.</summary>
    [Fact]
    public void SceneBoundsCoverTheHierarchy()
    {
        var root = new Node { Name = "root" };
        var parent = new Node { Name = "parent", Position = new Vector3(10f, 0f, 0f), Parent = root };
        var picker = Picker();
        Model(boxId, parent, Vector3.Zero);
        Model(boxId, parent, new Vector3(0f, 2f, 0f));

        var world = SceneBounds.Of(parent, picker);
        var inFrame = SceneBounds.Of(parent, picker,
            SurfaceMove.WorldToFrame(Transform.Identity with { Position = new Vector3(10f, 0f, 0f) }));

        AssertNear(new Vector3(9.75f, -0.25f, -0.25f), world.Min);
        AssertNear(new Vector3(10.25f, 2.25f, 0.25f), world.Max);
        AssertNear(new Vector3(-0.25f, -0.25f, -0.25f), inFrame.Min);
        Assert.True(SceneBounds.IsWithin(parent.Children[0], [parent]));
        Assert.False(SceneBounds.IsWithin(root, [parent]));
        Assert.True(SceneBounds.Of(new Node(), picker).IsEmpty);
    }

    /// <summary>A node above a floor, or sunk into it, or standing on it, ends with its lowest point on the floor.</summary>
    [Theory]
    [InlineData(4f)]
    [InlineData(1.1f)]
    [InlineData(1.25f)]
    public void FloorSnapRestsTheNodeOnTheFloor(float height)
    {
        var root = new Node { Name = "root" };
        Model(floorId, root, new Vector3(0f, 1f, 0f));
        var box = Model(boxId, root, new Vector3(0.5f, height, 0.5f));

        var moved = new FloorSnap(Picker()).Apply(root, [box], new SceneViewSettings());

        Assert.Same(box, Assert.Single(moved));
        AssertNear(new Vector3(0.5f, 1f + half, 0.5f), box.GlobalTransform.Position);
    }

    /// <summary>With nothing below, the node lands on Y = 0 and never on its own geometry or its own children.</summary>
    [Fact]
    public void FloorSnapFallsToTheGroundPlaneAndIgnoresItsOwnSubtree()
    {
        var root = new Node { Name = "root" };
        var box = Model(boxId, root, new Vector3(0f, 5f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f));
        Model(boxId, box, new Vector3(0f, -0.4f, 0f));

        new FloorSnap(Picker()).Apply(root, [box], new SceneViewSettings());

        var bounds = SceneBounds.Of(box, Picker());
        Assert.True(MathF.Abs(bounds.Min.Y) < 1e-4f, $"the lowest point is at {bounds.Min.Y}");
        Assert.True(MathF.Abs(Quaternion.Dot(box.Orientation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f))) > 0.9999f);
    }

    /// <summary>On a tilted floor the node rests on the highest point under its footprint, so no corner sinks in.</summary>
    [Fact]
    public void FloorSnapRestsOnTheHighestPointOfATiltedFloor()
    {
        var root = new Node { Name = "root" };
        var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -30f * MathF.PI / 180f);
        var origin = new Vector3(0f, 1f, 3f);
        Model(floorId, root, origin, tilt);
        var box = Model(boxId, root, new Vector3(0.2f, 6f, 3f));
        var normal = Vector3.Transform(Vector3.UnitY, tilt);

        new FloorSnap(Picker()).Apply(root, [box], new SceneViewSettings());

        float PlaneY(float x, float z) => origin.Y - (((normal.X * (x - origin.X)) + (normal.Z * (z - origin.Z))) / normal.Y);
        var expected = new[] { (0.2f, 3f), (0.2f - half, 3f - half), (0.2f + half, 3f - half), (0.2f - half, 3f + half),
            (0.2f + half, 3f + half) }.Max(column => PlaneY(column.Item1, column.Item2));
        Assert.True(MathF.Abs(SceneBounds.Of(box, Picker()).Min.Y - expected) < 1e-3f);
        Assert.True(box.GlobalTransform.Position.Y - half > PlaneY(0.2f, 3f) - 1e-3f);
    }

    /// <summary>Selected subtrees are not floors for each other, and a locked node stays where it was.</summary>
    [Fact]
    public void FloorSnapKeepsLockedNodesAndIgnoresTheOtherSelectedOnes()
    {
        var root = new Node { Name = "root" };
        var lower = Model(boxId, root, new Vector3(0f, 3f, 0f));
        var upper = Model(boxId, root, new Vector3(0f, 6f, 0f));
        var locked = Model(boxId, root, new Vector3(5f, 8f, 0f));
        var view = new SceneViewSettings();
        view.SetLocked(locked, true);

        var moved = new FloorSnap(Picker()).Apply(root, [lower, upper, locked], view);

        Assert.Equal([lower, upper], moved);
        AssertNear(new Vector3(0f, half, 0f), lower.GlobalTransform.Position);
        AssertNear(new Vector3(0f, half, 0f), upper.GlobalTransform.Position);
        AssertNear(new Vector3(5f, 8f, 0f), locked.GlobalTransform.Position);
    }

    /// <summary>A surface crossing the node's upper half, like a table over a chair, is not a floor for it.</summary>
    [Fact]
    public void FloorSnapIgnoresASurfaceAcrossTheUpperHalf()
    {
        var root = new Node { Name = "root" };
        Model(floorId, root, new Vector3(0f, 1f, 0f));
        Model(floorId, root, new Vector3(0f, 2.2f, 0f));
        var box = Model(boxId, root, new Vector3(0.5f, 2f, 0.5f));

        new FloorSnap(Picker()).Apply(root, [box], new SceneViewSettings());

        AssertNear(new Vector3(0.5f, 1f + half, 0.5f), box.GlobalTransform.Position);
    }

    /// <summary>The scene root holds every floor there is, so it never falls.</summary>
    [Fact]
    public void FloorSnapLeavesTheSceneRootInPlace()
    {
        var root = new Node { Name = "root" };
        Model(boxId, root, new Vector3(0f, 3f, 0f));

        Assert.Empty(new FloorSnap(Picker()).Apply(root, [root], new SceneViewSettings()));
        AssertNear(Vector3.Zero, root.GlobalTransform.Position);
    }

    /// <summary>The vertex nearest the pointer is found within the pixel radius, and not beyond it.</summary>
    [Fact]
    public void VertexSnapFindsTheNearestVertexWithinTheRadius()
    {
        var root = new Node { Name = "root" };
        var near = Model(boxId, root, new Vector3(-2f, 0f, 0f));
        Model(boxId, root, new Vector3(2f, 0f, 0f));
        var camera = Camera();
        var corner = new Vector3(2f + half, half, -half);
        var pointer = PixelOf(camera, corner) + new Vector2(3f, -2f);
        var snap = new VertexSnap(Picker());

        var found = snap.Nearest([root], false, camera, Viewport, pointer, 16f);
        var miss = snap.Nearest([root], false, camera, Viewport, pointer + new Vector2(0f, 200f), 16f);
        var anywhere = snap.Nearest([near], true, camera, Viewport, pointer, float.PositiveInfinity);

        Assert.NotNull(found);
        AssertNear(corner, found.Value.World, 1e-3f);
        Assert.Null(miss);
        Assert.Same(near, anywhere!.Value.Node);
    }

    /// <summary>Excluded nodes, hidden nodes and the root's own models offer no vertices.</summary>
    [Fact]
    public void VertexSnapSkipsExcludedAndHiddenNodes()
    {
        var root = new Node { Name = "root" };
        var kept = Model(boxId, root, new Vector3(2f, 0f, 0f));
        var skipped = Model(boxId, root, new Vector3(-2f, 0f, 0f));
        var camera = Camera();
        var pointer = PixelOf(camera, skipped.Position + new Vector3(half, half, -half));
        var snap = new VertexSnap(Picker());

        Assert.Null(snap.Nearest([root], false, camera, Viewport, pointer, 16f, exclude: node => node == skipped));
        var view = new SceneViewSettings();
        view.SetVisible(skipped, false);
        Assert.Null(snap.Nearest([root], false, camera, Viewport, pointer, 16f, view));
        Assert.NotNull(snap.Nearest([root], false, camera, Viewport, PixelOf(camera, kept.Position), 80f));
    }

    /// <summary>A submesh whose projected bounds are out of range is rejected before its vertices are looked at.</summary>
    [Fact]
    public void VertexSnapRejectsASubmeshByItsBoundsFirst()
    {
        var wrong = Box();
        wrong.SubMeshes = [new SubMesh(0, 36, Bounds: new Bounds(new Vector3(50f), new Vector3(51f)))];
        var picker = new SceneSurfacePicker(_ => wrong);
        var root = new Node { Name = "root" };
        Model(boxId, root, Vector3.Zero);
        var camera = Camera();
        var pointer = PixelOf(camera, new Vector3(half, half, -half));

        Assert.Null(new VertexSnap(picker).Nearest([root], false, camera, Viewport, pointer, 16f));
        Assert.NotNull(new VertexSnap(Picker()).Nearest([root], false, camera, Viewport, pointer, 16f));
    }

    /// <summary>The new options exist with their defaults on the Transform settings page.</summary>
    [Fact]
    public void ToolSettingsListTheSurfaceOptionsOnTheirPage()
    {
        var page = new SettingsPageDescriptor(new SceneToolSettings());

        Assert.Equal("gaya.turian.sceneTransform", page.Id);
        foreach (var name in new[] { nameof(SceneToolSettings.SurfaceSnap), nameof(SceneToolSettings.AlignToSurface),
                     nameof(SceneToolSettings.ParentToSurface) })
        {
            Assert.Equal(true, page.Defaults[name]);
        }
    }

    /// <summary>Saved values of the options come back, and a file that lacks them leaves them on.</summary>
    [Fact]
    public void ToolSettingsPersist()
    {
        var folder = Directory.CreateTempSubdirectory("turian-snap-settings-").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, """{ "gaya.turian.sceneTransform": { "SurfaceSnap": false, "ParentToSurface": false } }""");

            var loaded = UserSettingsFile.Load(new SceneToolSettings(), path);

            Assert.False(loaded.SurfaceSnap);
            Assert.True(loaded.AlignToSurface);
            Assert.False(loaded.ParentToSurface);
            File.WriteAllText(path, """{ "gaya.turian.sceneTransform": { "TranslationSnap": 2 } }""");
            Assert.True(UserSettingsFile.Load(new SceneToolSettings(), path).SurfaceSnap);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    static IEnumerable<Vector3> Corners(Bounds box)
    {
        for (var corner = 0; corner < 8; corner++)
        {
            yield return new Vector3((corner & 1) == 0 ? box.Min.X : box.Max.X,
                (corner & 2) == 0 ? box.Min.Y : box.Max.Y, (corner & 4) == 0 ? box.Min.Z : box.Max.Z);
        }
    }
}

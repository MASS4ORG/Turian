namespace Turian.Tests;

/// <summary>Tests <see cref="SceneSurfacePicker"/> against in-memory geometry, without a GPU.</summary>
public class SceneSurfacePickerTests
{
    static readonly Guid wallId = Guid.NewGuid();
    static readonly Guid triangleId = Guid.NewGuid();

    // A 2x2 wall in the XY plane facing +Z.
    static ModelBuilder Wall() => new()
    {
        Vertices =
        [
            new Vertex(new Vector3(-1f, -1f, 0f), Vector3.One),
            new Vertex(new Vector3(1f, -1f, 0f), Vector3.One),
            new Vertex(new Vector3(1f, 1f, 0f), Vector3.One),
            new Vertex(new Vector3(-1f, 1f, 0f), Vector3.One),
        ],
        Indices = [0, 1, 2, 0, 2, 3],
        SubMeshes = [new SubMesh(0, 6, Bounds: new Bounds(new Vector3(-1f, -1f, 0f), new Vector3(1f, 1f, 0f)))],
    };

    // The lower-left half of the wall, so its bounds cover a corner the triangle does not.
    static ModelBuilder Triangle() => new()
    {
        Vertices =
        [
            new Vertex(new Vector3(-1f, -1f, 0f), Vector3.One),
            new Vertex(new Vector3(1f, -1f, 0f), Vector3.One),
            new Vertex(new Vector3(-1f, 1f, 0f), Vector3.One),
        ],
        SubMeshes = [new SubMesh(0, 3, Bounds: new Bounds(new Vector3(-1f, -1f, 0f), new Vector3(1f, 1f, 0f)))],
    };

    static SceneSurfacePicker Picker() => new(static id => id == wallId ? Wall() : id == triangleId ? Triangle() : null);

    static Node ModelNode(Guid id, Transform? transform = null, Node? parent = null)
    {
        var node = new Node { Name = "model" };
        node.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(id) });
        node.Transform = transform ?? Transform.Identity;
        if (parent is not null)
        {
            node.Parent = parent;
        }

        return node;
    }

    static Ray Toward(Vector3 origin, Vector3 target) => new(origin, Vector3.Normalize(target - origin));

    static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected} but was {actual}");
    }

    /// <summary>A rotated, non-uniformly scaled node reports the world point and the world normal.</summary>
    [Fact]
    public void Pick_RotatedAndScaledNode_ReturnsWorldPointAndNormal()
    {
        var root = new Node { Name = "root" };
        var node = ModelNode(wallId, new Transform
        {
            Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f),
            Scale = new Vector3(2f, 3f, 4f),
        }, root);

        var hit = Picker().Pick(root, new Ray(new Vector3(10f, 0.5f, 0.25f), -Vector3.UnitX));

        Assert.NotNull(hit);
        Assert.Same(node, hit.Value.Node);
        AssertNear(new Vector3(0f, 0.5f, 0.25f), hit.Value.Point);
        AssertNear(Vector3.UnitX, hit.Value.Normal);
    }

    /// <summary>Of two surfaces along the ray, the nearer one wins whatever the hierarchy order.</summary>
    [Fact]
    public void Pick_TwoSurfaces_ReturnsNearest()
    {
        var root = new Node { Name = "root" };
        _ = ModelNode(wallId, new Transform { Position = new Vector3(0f, 0f, 5f) }, root);
        var near = ModelNode(wallId, parent: root);

        var hit = Picker().Pick(root, new Ray(new Vector3(0f, 0f, -10f), Vector3.UnitZ));

        Assert.Same(near, hit?.Node);
    }

    /// <summary>A ray through the bounding box but past the triangle misses.</summary>
    [Fact]
    public void Pick_InsideBoundsButOutsideTriangle_Misses()
    {
        var root = new Node { Name = "root" };
        _ = ModelNode(triangleId, parent: root);

        Assert.Null(Picker().Pick(root, new Ray(new Vector3(0.8f, 0.8f, -5f), Vector3.UnitZ)));
        Assert.NotNull(Picker().Pick(root, new Ray(new Vector3(-0.8f, -0.8f, -5f), Vector3.UnitZ)));
    }

    /// <summary>The normal faces the viewer from either side of a face.</summary>
    [Fact]
    public void Pick_BackSide_NormalFacesTheViewer()
    {
        var root = new Node { Name = "root" };
        _ = ModelNode(wallId, parent: root);
        var picker = Picker();

        var front = picker.Pick(root, new Ray(new Vector3(0f, 0f, 5f), -Vector3.UnitZ));
        var back = picker.Pick(root, new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ));

        AssertNear(Vector3.UnitZ, front!.Value.Normal);
        AssertNear(-Vector3.UnitZ, back!.Value.Normal);
    }

    /// <summary>A hidden node is not a surface, but a locked one still is.</summary>
    [Fact]
    public void Pick_HiddenNodeSkippedLockedNodeHit()
    {
        var root = new Node { Name = "root" };
        var node = ModelNode(wallId, parent: root);
        var settings = new SceneViewSettings();
        var ray = new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ);
        var picker = Picker();

        settings.SetLocked(node, true);
        Assert.Same(node, picker.Pick(root, ray, settings)?.Node);

        settings.SetVisible(node, false);
        Assert.Null(picker.Pick(root, ray, settings));
    }

    /// <summary>A model that cannot be read is read once and never hits.</summary>
    [Fact]
    public void Pick_UnreadableModel_ReadOnceAndNoHit()
    {
        var reads = 0;
        var picker = new SceneSurfacePicker(_ =>
        {
            reads++;
            throw new InvalidDataException("broken");
        });
        var root = new Node { Name = "root" };
        _ = ModelNode(wallId, parent: root);
        var ray = new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ);

        Assert.Null(picker.Pick(root, ray));
        Assert.Null(picker.Pick(root, ray));
        Assert.Equal(1, reads);
        Assert.True(picker.LocalBounds(wallId).IsEmpty);
    }

    /// <summary>Invalidating a model reads it again on the next pick.</summary>
    [Fact]
    public void Invalidate_ReadsTheModelAgain()
    {
        var reads = 0;
        var picker = new SceneSurfacePicker(_ =>
        {
            reads++;
            return Wall();
        });
        var root = new Node { Name = "root" };
        _ = ModelNode(wallId, parent: root);
        var ray = new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ);

        _ = picker.Pick(root, ray);
        _ = picker.Pick(root, ray);
        picker.Invalidate(wallId);
        _ = picker.Pick(root, ray);

        Assert.Equal(2, reads);
    }

    /// <summary>Each instance of an instanced model is a surface placed relative to its node.</summary>
    [Fact]
    public void Pick_InstancedModel_HitsTheInstance()
    {
        var root = new Node { Name = "root" };
        var node = new Node { Name = "instanced", Parent = root };
        node.AddComponent(new InstancedModelComponent
        {
            Model = new AssetReference<ModelAsset>(wallId),
            Instances = [new MeshInstance(new Transform { Position = new Vector3(10f, 0f, 0f) })],
        });
        var picker = Picker();

        var hit = picker.Pick(root, new Ray(new Vector3(10f, 0f, -5f), Vector3.UnitZ));

        Assert.Same(node, hit?.Node);
        AssertNear(new Vector3(10f, 0f, 0f), hit!.Value.Point);
        Assert.Null(picker.Pick(root, new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ)));
    }

    /// <summary>A disabled model component on an active node is not a surface, whichever component kind it is.</summary>
    [Fact]
    public void Pick_InactiveComponentOnActiveNode_IsNotASurface()
    {
        var root = new Node { Name = "root" };
        var model = ModelNode(wallId, parent: root);
        var instanced = new Node { Name = "instanced", Position = new Vector3(10f, 0f, 0f), Parent = root };
        var instancedComponent = new InstancedModelComponent
        {
            Model = new AssetReference<ModelAsset>(wallId),
            Instances = [new MeshInstance(Transform.Identity)],
        };
        instanced.AddComponent(instancedComponent);
        var picker = Picker();
        var modelRay = new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ);
        var instancedRay = new Ray(new Vector3(10f, 0f, -5f), Vector3.UnitZ);
        Assert.NotNull(picker.Pick(root, modelRay));
        Assert.NotNull(picker.Pick(root, instancedRay));

        model.GetComponent<ModelComponent>()!.IsActive = false;
        instancedComponent.IsActive = false;

        Assert.True(model.IsActiveInHierarchy);
        Assert.True(instanced.IsActiveInHierarchy);
        Assert.Null(picker.Pick(root, modelRay));
        Assert.Null(picker.Pick(root, instancedRay));
    }

    /// <summary>A model with neither indices nor submesh bounds is read as a triangle list and bounded by its vertices.</summary>
    [Fact]
    public void Pick_UnindexedModelWithoutSubMeshBounds_UsesTheVertices()
    {
        var soup = new ModelBuilder
        {
            Vertices = Triangle().Vertices,
            SubMeshes = [new SubMesh(0, 3)],
        };
        var picker = new SceneSurfacePicker(_ => soup);
        var root = new Node { Name = "root" };
        _ = ModelNode(wallId, parent: root);

        Assert.NotNull(picker.Pick(root, new Ray(new Vector3(-0.8f, -0.8f, -5f), Vector3.UnitZ)));
        Assert.Null(picker.Pick(root, new Ray(new Vector3(0.8f, 0.8f, -5f), Vector3.UnitZ)));
        AssertNear(new Vector3(-1f, -1f, 0f), picker.LocalBounds(wallId).Min);
        AssertNear(new Vector3(1f, 1f, 0f), picker.LocalBounds(wallId).Max);
    }

    /// <summary>A triangle that points past the vertex array is skipped without hiding the valid ones.</summary>
    [Fact]
    public void Pick_IndexOutsideTheVertices_SkipsOnlyThatTriangle()
    {
        var model = new ModelBuilder { Vertices = Triangle().Vertices, Indices = [0, 1, 99, 0, 1, 2] };
        var picker = new SceneSurfacePicker(_ => model);
        var root = new Node { Name = "root" };
        _ = ModelNode(wallId, parent: root);

        Assert.NotNull(picker.Pick(root, new Ray(new Vector3(-0.8f, -0.8f, -5f), Vector3.UnitZ)));
    }

    /// <summary>A ray parallel to a face and a node scaled to nothing never hit.</summary>
    [Fact]
    public void Pick_ParallelRayOrCollapsedNode_Misses()
    {
        var root = new Node { Name = "root" };
        var collapsed = ModelNode(wallId, new Transform { Position = new Vector3(0f, 0f, 3f), Scale = Vector3.Zero }, root);
        var picker = Picker();

        Assert.Null(picker.Pick(root, new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ)));
        collapsed.Transform = Transform.Identity;
        Assert.Null(picker.Pick(root, new Ray(new Vector3(-5f, 0f, 0f), Vector3.UnitX)));
        Assert.NotNull(picker.Pick(root, new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ)));
    }

    /// <summary>A millimetre-sized model is still hit.</summary>
    [Fact]
    public void Pick_MillimetreModel_Hits()
    {
        var root = new Node { Name = "root" };
        _ = ModelNode(wallId, new Transform { Scale = new Vector3(0.001f) }, root);

        var hit = Picker().Pick(root, new Ray(new Vector3(0.0002f, 0f, -1f), Vector3.UnitZ));

        Assert.NotNull(hit);
    }

    /// <summary>The model bounds are the union of the submesh bounds.</summary>
    [Fact]
    public void LocalBounds_ReturnsSubMeshUnion()
    {
        var bounds = Picker().LocalBounds(wallId);

        AssertNear(new Vector3(-1f, -1f, 0f), bounds.Min);
        AssertNear(new Vector3(1f, 1f, 0f), bounds.Max);
    }

    /// <summary>A model on the root is never drawn, so it is no surface, while one on a child behind it is.</summary>
    [Fact]
    public void Pick_ModelOnTheRoot_IsIgnoredInFavourOfADescendant()
    {
        var root = new Node { Name = "root" };
        root.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(wallId) });
        var picker = Picker();
        var ray = new Ray(new Vector3(0f, 0f, -10f), Vector3.UnitZ);

        Assert.Null(picker.Pick(root, ray));

        var behind = ModelNode(wallId, new Transform { Position = new Vector3(0f, 0f, 5f) }, root);
        Assert.Same(behind, picker.Pick(root, ray)?.Node);
    }
}

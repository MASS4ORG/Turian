namespace Turian.Tests;

/// <summary>Tests <see cref="ModelPlacement"/>, the pure rules for where a dropped model lands.</summary>
public class ModelPlacementTests
{
    static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected} but was {actual}");
    }

    /// <summary>The model's up follows the surface normal for floors, walls and ceilings, never producing NaN.</summary>
    [Theory]
    [InlineData(0f, 1f, 0f)]
    [InlineData(1f, 0f, 0f)]
    [InlineData(0f, 0f, -1f)]
    [InlineData(0f, -1f, 0f)]
    [InlineData(0.6f, 0.8f, 0f)]
    public void OnSurface_UpFollowsTheNormal(float x, float y, float z)
    {
        var normal = new Vector3(x, y, z);

        var transform = ModelPlacement.OnSurface(Vector3.Zero, normal, Bounds.Empty);

        Assert.False(float.IsNaN(transform.Orientation.X + transform.Orientation.W));
        AssertNear(normal, transform.Up);
        Assert.Equal(Vector3.One, transform.Scale);
    }

    /// <summary>A floor keeps the identity orientation.</summary>
    [Fact]
    public void OnSurface_FlatFloor_IsIdentityOrientation()
    {
        var transform = ModelPlacement.OnSurface(new Vector3(1f, 2f, 3f), Vector3.UnitY, Bounds.Empty);

        Assert.Equal(Quaternion.Identity, transform.Orientation);
        Assert.Equal(new Vector3(1f, 2f, 3f), transform.Position);
    }

    /// <summary>The lowest point of the model lands on the surface point, along the normal.</summary>
    [Fact]
    public void OnSurface_BaseRestsOnTheSurface()
    {
        var normal = Vector3.UnitX;
        var point = new Vector3(4f, 1f, 2f);
        var bounds = new Bounds(new Vector3(-1f, -0.5f, -1f), new Vector3(1f, 1.5f, 1f));

        var transform = ModelPlacement.OnSurface(point, normal, bounds);

        var lowest = transform.Position + Vector3.Transform(new Vector3(0f, bounds.Min.Y, 0f), transform.Orientation);
        AssertNear(point, lowest);
    }

    /// <summary>With no geometry hit, the ray lands on the ground plane facing up, even from below.</summary>
    [Fact]
    public void Resolve_NoHit_UsesGroundPlane()
    {
        var above = ModelPlacement.Resolve(null,
            new Ray(new Vector3(0f, 5f, 0f), Vector3.Normalize(new Vector3(1f, -1f, 0f))), 100f);
        var below = ModelPlacement.Resolve(null,
            new Ray(new Vector3(0f, -5f, 0f), Vector3.Normalize(new Vector3(1f, 1f, 0f))), 100f);

        Assert.Null(above.Surface);
        AssertNear(new Vector3(5f, 0f, 0f), above.Point);
        AssertNear(Vector3.UnitY, above.Normal);
        AssertNear(new Vector3(5f, 0f, 0f), below.Point);
        AssertNear(Vector3.UnitY, below.Normal);
    }

    /// <summary>Looking at the sky places the model ten units along the ray.</summary>
    [Fact]
    public void Resolve_Sky_PlacesTenUnitsAway()
    {
        var ray = new Ray(new Vector3(0f, 5f, 0f), Vector3.Normalize(new Vector3(1f, 1f, 0f)));

        var result = ModelPlacement.Resolve(null, ray, 100f);

        AssertNear(ray.GetPoint(10f), result.Point);
        AssertNear(Vector3.UnitY, result.Normal);
    }

    /// <summary>A geometry hit wins over the ground plane.</summary>
    [Fact]
    public void Resolve_Hit_UsesTheHit()
    {
        var node = new Node { Name = "wall" };
        var hit = new SurfaceHit(node, new Vector3(1f, 2f, 3f), Vector3.UnitZ);

        var result = ModelPlacement.Resolve(hit, new Ray(Vector3.Zero, Vector3.UnitZ), 100f);

        Assert.Same(node, result.Surface);
        Assert.Equal(hit.Point, result.Point);
        Assert.Equal(hit.Normal, result.Normal);
    }

    /// <summary>A locked surface hands the model to its nearest selectable ancestor, else the root.</summary>
    [Fact]
    public void ParentFor_LockedSurface_UsesNearestSelectableAncestor()
    {
        var root = new Node { Name = "root" };
        var group = new Node { Name = "group", Parent = root };
        var locked = new Node { Name = "locked", Parent = group };
        var settings = new SceneViewSettings();

        Assert.Same(locked, ModelPlacement.ParentFor(locked, root, settings));

        settings.SetLocked(locked, true);
        Assert.Same(group, ModelPlacement.ParentFor(locked, root, settings));

        settings.SetLocked(group, true);
        Assert.Same(root, ModelPlacement.ParentFor(locked, root, settings));
        Assert.Same(root, ModelPlacement.ParentFor(null, root, settings));
    }

    /// <summary>A world transform survives being re-expressed under a scaled, rotated parent.</summary>
    [Fact]
    public void WorldTransform_SurvivesParenting()
    {
        var parent = new Node
        {
            Name = "parent",
            Transform = new Transform
            {
                Position = new Vector3(3f, 1f, -2f),
                Orientation = Quaternion.CreateFromYawPitchRoll(0.7f, 0.2f, 0.1f),
                Scale = new Vector3(2f, 2f, 2f),
            },
        };
        var world = ModelPlacement.OnSurface(new Vector3(5f, 0f, 1f), Vector3.Normalize(new Vector3(1f, 1f, 0f)),
            new Bounds(Vector3.Zero, Vector3.One));
        var child = new Node { Name = "child" };

        child.Transform = world.RemoveParent(parent.GlobalTransform);
        child.Parent = parent;

        AssertNear(world.Position, child.GlobalTransform.Position);
        AssertNear(world.Up, child.GlobalTransform.Up);
    }
}

namespace Turian.Editor.Core;

/// <summary>Decides where a model dragged into the Scene view lands: on the surface under the pointer, or in the air.</summary>
public static class ModelPlacement
{
    const float flatTolerance = 1e-4f;
    const float arcTolerance = 1e-6f;
    const float airDistance = 10f;

    /// <summary>Picks the surface, the ground plane or a point in the air for a pointer ray, in that order.</summary>
    /// <param name="hit">The geometry hit by the ray, if any.</param>
    /// <param name="ray">The pointer ray.</param>
    /// <param name="maxDistance">The farthest distance the ground plane counts at.</param>
    /// <returns>The node hit (null off geometry), the point and the unit normal to place against.</returns>
    public static (Node? Surface, Vector3 Point, Vector3 Normal) Resolve(SurfaceHit? hit, Ray ray, float maxDistance)
    {
        if (hit is { } surface)
        {
            return (surface.Node, surface.Point, surface.Normal);
        }

        if (MathF.Abs(ray.Direction.Y) > flatTolerance)
        {
            var distance = -ray.Origin.Y / ray.Direction.Y;
            if (distance > 0f && distance <= maxDistance)
            {
                return (null, ray.GetPoint(distance), Mathf.Up);
            }
        }

        return (null, ray.GetPoint(airDistance), Mathf.Up);
    }

    /// <summary>Creates the detached node for a dropped model: a linked instance of its imported prefab, else one node drawing the whole model.</summary>
    /// <param name="database">The database holding the model and its imported prefab.</param>
    /// <param name="modelId">The model asset.</param>
    /// <param name="name">The root node's name.</param>
    /// <param name="loader">Resolves the data assets the prefab references, or null to leave them pending.</param>
    public static Node CreateModelNode(AssetDatabase database, Guid modelId, string name, IAssetLoader? loader = null)
    {
        var node = CreatePrefabNode(database, AssetIdFactory.Derive(modelId, "prefab"), name, loader);
        if (node is null)
        {
            node = new Node { Name = name };
            node.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(modelId) });
        }

        return node;
    }

    /// <summary>Creates the detached, linked instance of a prefab with fresh ids, its nested prefabs expanded.</summary>
    /// <param name="database">The database holding the prefab and the prefabs nested in it.</param>
    /// <param name="prefabId">The prefab asset, a user prefab or a model's imported one.</param>
    /// <param name="name">The root node's name.</param>
    /// <param name="loader">Resolves the data assets the prefab references, or null to leave them pending.</param>
    /// <returns>The instance root, or null when the prefab cannot be read.</returns>
    public static Node? CreatePrefabNode(AssetDatabase database, Guid prefabId, string name, IAssetLoader? loader = null)
    {
        string? Load(Guid id) => PrefabInstances.ReadPrefabJson(database, id);
        if (Load(prefabId) is null)
        {
            return null;
        }

        var json = PrefabInstances.Expand(PrefabInstances.CreateInstanceJson(prefabId, Guid.NewGuid()), Load);
        var node = Serializer.LoadData<Node>(json, loader);
        if (node is not null)
        {
            node.Name = name;
        }

        return node;
    }

    /// <summary>Rotates a model's up axis onto <paramref name="normal"/> and rests its base on <paramref name="point"/>.</summary>
    /// <param name="point">The world-space point on the surface.</param>
    /// <param name="normal">The unit surface normal.</param>
    /// <param name="localBounds">The model's bounds, or empty to skip the base offset.</param>
    /// <param name="align">False keeps the model upright and rests the lowest point of its bounds on the point.</param>
    public static Transform OnSurface(Vector3 point, Vector3 normal, Bounds localBounds, bool align = true)
    {
        normal = align ? normal : Mathf.Up;
        return new Transform
        {
            Position = localBounds.IsEmpty ? point : point - (normal * localBounds.Min.Y),
            Orientation = ShortestArc(Mathf.Up, normal),
        };
    }

    /// <summary>Rounds a point to the world grid, then slides it along the normal back onto the plane it came from.</summary>
    /// <param name="point">A point on a surface.</param>
    /// <param name="normal">The unit normal of that surface.</param>
    /// <param name="interval">The grid interval in world units; zero or less returns the point unchanged.</param>
    public static Vector3 SnapToGrid(Vector3 point, Vector3 normal, float interval)
    {
        if (interval <= 0f)
        {
            return point;
        }

        var grid = new Vector3(MathF.Round(point.X / interval), MathF.Round(point.Y / interval),
            MathF.Round(point.Z / interval)) * interval;
        return grid - (normal * Vector3.Dot(grid - point, normal));
    }

    /// <summary>The rotation that turns the unit vector <paramref name="from"/> onto <paramref name="to"/> by the shortest arc.</summary>
    public static Quaternion Between(Vector3 from, Vector3 to) => ShortestArc(from, to);

    /// <summary>The nearest of <paramref name="surface"/> and its ancestors the Scene view lets be selected, else the root.</summary>
    /// <param name="surface">The node that was hit, if any.</param>
    /// <param name="root">The scene root, used when no candidate can be selected.</param>
    /// <param name="settings">The Scene view locks.</param>
    public static Node ParentFor(Node? surface, Node root, SceneViewSettings settings)
    {
        for (var node = surface; node is not null; node = node.Parent)
        {
            if (settings.CanSelect(node))
            {
                return node;
            }
        }

        return root;
    }

    static Quaternion ShortestArc(Vector3 from, Vector3 to)
    {
        var dot = Vector3.Dot(from, to);
        if (dot > 1f - arcTolerance)
        {
            return Quaternion.Identity;
        }

        // Opposite vectors have no unique arc, so turn half way round any axis perpendicular to them.
        if (dot < -1f + arcTolerance)
        {
            return Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
        }

        var axis = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(axis, 1f + dot));
    }
}

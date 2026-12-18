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

    /// <summary>Creates the detached node for a dropped model: its imported hierarchy, else one node drawing the whole model.</summary>
    /// <param name="database">The database holding the model and its imported prefab.</param>
    /// <param name="modelId">The model asset.</param>
    /// <param name="name">The root node's name.</param>
    public static Node CreateModelNode(AssetDatabase database, Guid modelId, string name)
    {
        var node = LoadHierarchy(database, AssetIdFactory.Derive(modelId, "prefab"));
        if (node is null)
        {
            node = new Node();
            node.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(modelId) });
        }

        node.Name = name;
        return node;
    }

    static Node? LoadHierarchy(AssetDatabase database, Guid prefabId)
    {
        if (PrefabInstances.ReadPrefabJson(database, prefabId) is not { } prefab)
        {
            return null;
        }

        var json = PrefabInstances.Expand(PrefabInstances.CreateInstanceJson(prefabId, Guid.NewGuid()), _ => prefab);
        var node = Serializer.LoadData<Node>(json);
        // An imported prefab's source is the model file itself, so a live link would let "Apply to Prefab" overwrite it.
        node?.PrefabInstance = null;
        return node;
    }

    /// <summary>Rotates a model's up axis onto <paramref name="normal"/> and rests its base on <paramref name="point"/>.</summary>
    /// <param name="point">The world-space point on the surface.</param>
    /// <param name="normal">The unit surface normal.</param>
    /// <param name="localBounds">The model's bounds, or empty to skip the base offset.</param>
    public static Transform OnSurface(Vector3 point, Vector3 normal, Bounds localBounds) => new()
    {
        Position = localBounds.IsEmpty ? point : point - (normal * localBounds.Min.Y),
        Orientation = ShortestArc(Mathf.Up, normal),
    };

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

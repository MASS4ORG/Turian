using System.Diagnostics.CodeAnalysis;

namespace Turian.Editor.Core;

/// <summary>A point on model geometry the pointer ray hit, with the surface normal facing the viewer.</summary>
/// <param name="Node">The node whose model was hit.</param>
/// <param name="Point">The world-space hit point.</param>
/// <param name="Normal">The unit world-space normal, flipped to face the ray's origin.</param>
public readonly record struct SurfaceHit(Node Node, Vector3 Point, Vector3 Normal);

/// <summary>
/// Casts rays against the triangles of the scene's models, with no GPU, so the point and normal under the pointer
/// are known exactly. Geometry is read once per model asset and kept until it is invalidated.
/// </summary>
/// <param name="readGeometry">Reads a model asset's geometry, or returns null when it cannot.</param>
public sealed class SceneSurfacePicker(Func<Guid, ModelBuilder?> readGeometry)
{
    // A parallel test relative to the edge and ray lengths, so millimetre and kilometre triangles are judged alike.
    const float parallelTolerance = 1e-16f;

    readonly ConcurrentDictionary<Guid, ModelBuilder?> geometry = new();
    readonly ConcurrentDictionary<Guid, Bounds> bounds = new();

    struct Candidate
    {
        public Node? Node;
        public float Distance;
        public Vector3 A;
        public Vector3 B;
        public Vector3 C;
        public Matrix4x4 World;
    }

    /// <summary>Finds the nearest model triangle along <paramref name="ray"/> among the descendants of the root.</summary>
    /// <param name="root">Root of the hierarchy to search; models on the root itself are not surfaces.</param>
    /// <param name="ray">The world-space ray with a normalized direction.</param>
    /// <param name="settings">The Scene view visibility and layers; locked nodes still count as surfaces.</param>
    /// <returns>The hit, or null when the ray meets no geometry.</returns>
    public SurfaceHit? Pick(Node root, Ray ray, SceneViewSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(root);

        // shortcut: linear triangle scan and synchronous first read, add a BVH when dense scenes stutter while dragging
        var best = new Candidate { Distance = float.PositiveInfinity };
        foreach (var component in Node.GetComponentsInChildren<ModelComponent>(root))
        {
            // The renderer draws only the root's descendants, so a model on the root itself is invisible.
            if (!ReferenceEquals(component.Node, root)
                && TryGetSurface(component, component.ModelAssetId, settings, out var node, out var model))
            {
                var (start, count) = component.TryGetSubMeshRange(out var first, out var length)
                    ? (first, length) : (0, int.MaxValue);
                Test(node, model, node.GlobalTransform.Matrix4X4(), start, count, ray, ref best);
            }
        }

        foreach (var component in Node.GetComponentsInChildren<InstancedModelComponent>(root))
        {
            if (ReferenceEquals(component.Node, root)
                || !TryGetSurface(component, component.ModelAssetId, settings, out var node, out var model))
            {
                continue;
            }

            var nodeMatrix = node.GlobalTransform.Matrix4X4();
            for (var i = 0; i < component.Count; i++)
            {
                Test(node, model, component[i].Transform.Matrix4X4() * nodeMatrix, 0, int.MaxValue, ray, ref best);
            }
        }

        return best.Node is null ? null : ToHit(best, ray);
    }

    /// <summary>The union of a model's submesh bounds, or <see cref="Bounds.Empty"/> when it cannot be read.</summary>
    /// <param name="modelAssetId">The model asset.</param>
    public Bounds LocalBounds(Guid modelAssetId) =>
        modelAssetId == Guid.Empty || Geometry(modelAssetId) is not { } model
            ? Bounds.Empty
            : bounds.GetOrAdd(modelAssetId, _ => ComputeBounds(model));

    /// <summary>Forgets one cached model so the next pick reads it again.</summary>
    /// <param name="modelAssetId">The model asset.</param>
    public void Invalidate(Guid modelAssetId)
    {
        geometry.TryRemove(modelAssetId, out _);
        bounds.TryRemove(modelAssetId, out _);
    }

    /// <summary>Forgets every cached model.</summary>
    public void Clear()
    {
        geometry.Clear();
        bounds.Clear();
    }

    bool TryGetSurface(Component component, Guid modelAssetId, SceneViewSettings? settings,
        [NotNullWhen(true)] out Node? node, out ModelBuilder model)
    {
        node = component.Node;
        model = default;
        if (!component.IsActive || node is null || !Eligible(node, settings) || Geometry(modelAssetId) is not { } read)
        {
            return false;
        }

        model = read;
        return true;
    }

    static bool Eligible(Node node, SceneViewSettings? settings) =>
        node.IsActiveInHierarchy && (settings is null
            || (settings.IsVisible(node) && settings.VisibleLayers.Contains(node.RenderLayer)));

    static bool Usable(Bounds box) => !box.IsEmpty && box.Size != Vector3.Zero;

    ModelBuilder? Geometry(Guid modelAssetId) =>
        modelAssetId == Guid.Empty ? null : geometry.GetOrAdd(modelAssetId, Read);

    ModelBuilder? Read(Guid modelAssetId)
    {
        try
        {
            if (readGeometry(modelAssetId) is not { } model)
            {
                return null;
            }

            if (model.SubMeshes is not { Count: > 0 })
            {
                model.SubMeshes = [new SubMesh(0, (uint)ElementCount(model))];
            }

            return model;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to read geometry of model asset {AssetId}", modelAssetId);
            return null;
        }
    }

    static Bounds ComputeBounds(ModelBuilder model)
    {
        var union = Bounds.Empty;
        foreach (var sub in model.SubMeshes)
        {
            if (Usable(sub.Bounds))
            {
                union = union.Encapsulate(sub.Bounds);
            }
        }

        if (!union.IsEmpty)
        {
            return union;
        }

        foreach (var vertex in model.Vertices)
        {
            union = union.Encapsulate(vertex.Position);
        }

        return union;
    }

    static void Test(Node node, ModelBuilder model, Matrix4x4 world, int start, int count, Ray ray, ref Candidate best)
    {
        if (!Matrix4x4.Invert(world, out var inverse))
        {
            return;
        }

        // The direction is left unnormalized, so the ray parameter is the same distance in every local space.
        var local = new Ray(Vector3.Transform(ray.Origin, inverse), Vector3.TransformNormal(ray.Direction, inverse));
        var last = (int)Math.Min((long)start + count, model.SubMeshes.Count);
        for (var i = start; i < last; i++)
        {
            var sub = model.SubMeshes[i];
            if (!Usable(sub.Bounds) || (sub.Bounds.TryIntersect(local, out var enter) && enter < best.Distance))
            {
                TestTriangles(node, model, sub, world, local, ref best);
            }
        }
    }

    static void TestTriangles(Node node, ModelBuilder model, SubMesh sub, Matrix4x4 world, Ray local, ref Candidate best)
    {
        var end = Math.Min((long)sub.IndexStart + sub.IndexCount, ElementCount(model));
        for (long index = sub.IndexStart; index + 2 < end; index += 3)
        {
            if (TryGetVertex(model, index, out var a) && TryGetVertex(model, index + 1, out var b)
                && TryGetVertex(model, index + 2, out var c)
                && Intersect(local, a, b, c, out var distance) && distance < best.Distance)
            {
                best = new Candidate { Node = node, Distance = distance, A = a, B = b, C = c, World = world };
            }
        }
    }

    static int ElementCount(ModelBuilder model) =>
        model.Indices.Length > 0 ? model.Indices.Length : model.Vertices.Length;

    static bool TryGetVertex(ModelBuilder model, long index, out Vector3 position)
    {
        var vertex = model.Indices.Length > 0 ? model.Indices[index] : index;
        var valid = vertex < model.Vertices.Length;
        position = valid ? model.Vertices[vertex].Position : default;
        return valid;
    }

    // Moeller-Trumbore, two-sided because the renderer does not cull back faces.
    static bool Intersect(Ray ray, Vector3 a, Vector3 b, Vector3 c, out float distance)
    {
        distance = 0f;
        var edge1 = b - a;
        var edge2 = c - a;
        var p = Vector3.Cross(ray.Direction, edge2);
        var determinant = Vector3.Dot(edge1, p);
        if (determinant * determinant
            <= parallelTolerance * edge1.LengthSquared() * edge2.LengthSquared() * ray.Direction.LengthSquared())
        {
            return false;
        }

        var inverse = 1f / determinant;
        var offset = ray.Origin - a;
        var u = Vector3.Dot(offset, p) * inverse;
        if (u < 0f || u > 1f)
        {
            return false;
        }

        var q = Vector3.Cross(offset, edge1);
        var v = Vector3.Dot(ray.Direction, q) * inverse;
        if (v < 0f || u + v > 1f)
        {
            return false;
        }

        distance = Vector3.Dot(edge2, q) * inverse;
        return distance >= 0f;
    }

    static SurfaceHit? ToHit(Candidate hit, Ray ray)
    {
        var a = Vector3.Transform(hit.A, hit.World);
        var normal = Vector3.Cross(Vector3.Transform(hit.B, hit.World) - a, Vector3.Transform(hit.C, hit.World) - a);
        if (normal.LengthSquared() <= 0f)
        {
            return null;
        }

        normal = Vector3.Normalize(normal);
        return new SurfaceHit(hit.Node!, ray.GetPoint(hit.Distance),
            Vector3.Dot(normal, ray.Direction) > 0f ? -normal : normal);
    }
}

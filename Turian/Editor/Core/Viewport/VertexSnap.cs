namespace Turian.Editor.Core;

/// <summary>A model vertex found near the pointer.</summary>
/// <param name="Node">The node that draws the vertex.</param>
/// <param name="World">The vertex in world space.</param>
/// <param name="Screen">The vertex in viewport pixels.</param>
public readonly record struct SnapVertex(Node Node, Vector3 World, Vector2 Screen);

/// <summary>
/// Finds the model vertex nearest the pointer in screen space. Geometry is the picker's cache, and a submesh whose
/// projected bounds are too far from the pointer to hold a closer vertex is skipped without reading its vertices.
/// </summary>
/// <param name="surfaces">The picker whose cached model geometry is searched.</param>
public sealed class VertexSnap(SceneSurfacePicker surfaces)
{
    /// <summary>The vertex nearest <paramref name="pointer"/> under the roots, within the pixel radius.</summary>
    /// <param name="roots">Roots of the hierarchies to search.</param>
    /// <param name="includeRoots">Whether models on the roots themselves count; the scene root's never do.</param>
    /// <param name="camera">The camera the pointer looks through.</param>
    /// <param name="viewportSize">Viewport size in pixels.</param>
    /// <param name="pointer">Pointer position in viewport pixels.</param>
    /// <param name="radius">The farthest a vertex may be from the pointer, in pixels; infinity accepts any.</param>
    /// <param name="settings">The Scene view visibility and layers, as for picking.</param>
    /// <param name="exclude">Nodes whose vertices are skipped, or null.</param>
    public SnapVertex? Nearest(IEnumerable<Node> roots, bool includeRoots, ICamera camera, Vector2 viewportSize,
        Vector2 pointer, float radius, SceneViewSettings? settings = null, Func<Node, bool>? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var viewProjection = camera.GetViewMatrix() * camera.GetProjectionMatrix();
        var best = float.IsPositiveInfinity(radius) ? float.PositiveInfinity : radius;
        SnapVertex? found = null;
        foreach (var root in roots)
        {
            foreach (var part in surfaces.Parts(root, settings, exclude, includeRoots))
            {
                found = NearestIn(part, part.World * viewProjection, viewportSize, pointer, ref best) ?? found;
            }
        }

        return found;
    }

    static SnapVertex? NearestIn(SceneSurfacePicker.Part part, Matrix4x4 toClip, Vector2 viewportSize, Vector2 pointer,
        ref float best)
    {
        SnapVertex? found = null;
        var last = (int)Math.Min((long)part.Start + part.Count, part.Model.SubMeshes.Count);
        for (var i = part.Start; i < last; i++)
        {
            var sub = part.Model.SubMeshes[i];
            var skipped = SceneSurfacePicker.Usable(sub.Bounds)
                && !MayHoldCloser(sub.Bounds, toClip, viewportSize, pointer, best);
            if (!skipped && Scan(part.Model, sub, toClip, viewportSize, pointer, ref best) is { } local)
            {
                found = new SnapVertex(part.Node, Vector3.Transform(local.Position, part.World), local.Screen);
            }
        }

        return found;
    }

    static (Vector3 Position, Vector2 Screen)? Scan(ModelBuilder model, SubMesh sub, Matrix4x4 toClip,
        Vector2 viewportSize, Vector2 pointer, ref float best)
    {
        (Vector3, Vector2)? result = null;
        var end = Math.Min((long)sub.IndexStart + sub.IndexCount, SceneSurfacePicker.ElementCount(model));
        for (long index = sub.IndexStart; index < end; index++)
        {
            if (SceneSurfacePicker.TryGetVertex(model, index, out var position)
                && ToPixel(position, toClip, viewportSize) is { } pixel
                && Vector2.Distance(pixel, pointer) is var distance && distance < best)
            {
                best = distance;
                result = (position, pixel);
            }
        }

        return result;
    }

    // A box that reaches the camera's plane projects to nothing sensible, so it is never rejected.
    static bool MayHoldCloser(Bounds box, Matrix4x4 toClip, Vector2 viewportSize, Vector2 pointer, float within)
    {
        var low = new Vector2(float.PositiveInfinity);
        var high = new Vector2(float.NegativeInfinity);
        for (var corner = 0; corner < 8; corner++)
        {
            var point = new Vector3((corner & 1) == 0 ? box.Min.X : box.Max.X,
                (corner & 2) == 0 ? box.Min.Y : box.Max.Y, (corner & 4) == 0 ? box.Min.Z : box.Max.Z);
            if (ToPixel(point, toClip, viewportSize) is not { } pixel)
            {
                return true;
            }

            low = Vector2.Min(low, pixel);
            high = Vector2.Max(high, pixel);
        }

        var nearest = Vector2.Clamp(pointer, low, high);
        return Vector2.Distance(nearest, pointer) < within;
    }

    static Vector2? ToPixel(Vector3 local, Matrix4x4 toClip, Vector2 viewportSize)
    {
        var clip = Vector4.Transform(new Vector4(local, 1f), toClip);
        return clip.W <= 1e-6f ? null
            : new Vector2((((clip.X / clip.W) + 1f) * 0.5f * viewportSize.X), (((clip.Y / clip.W) + 1f) * 0.5f * viewportSize.Y));
    }
}

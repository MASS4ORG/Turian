namespace Turian.Editor.Core;

/// <summary>
/// Poses a rigid selection on a surface: its bounds rest on the surface plane, centred on the point, and its up axis
/// optionally follows the surface normal. The selection is described by one frame and its bounds in that frame.
/// </summary>
public sealed class SurfaceMove
{
    readonly Transform frame;
    readonly Vector3 centre;
    readonly Vector3[] corners;

    /// <summary>Describes the selection's frame at the start of a gesture.</summary>
    /// <param name="frame">The frame's world pose; its scale is ignored.</param>
    /// <param name="frameBounds">What the selection draws, measured in the frame's space; empty rests the frame's origin.</param>
    public SurfaceMove(Transform frame, Bounds frameBounds)
    {
        this.frame = frame;
        centre = frameBounds.IsEmpty ? Vector3.Zero : frameBounds.Center;
        corners = frameBounds.IsEmpty ? [] : [.. Corners(frameBounds)];
    }

    /// <summary>The frame's pose when the gesture began, which the selection is moved from.</summary>
    public Transform Start => frame;

    /// <summary>The matrix that takes world space into a frame posed at <paramref name="pose"/>, for measuring bounds in it.</summary>
    public static Matrix4x4 WorldToFrame(Transform pose) =>
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(pose.Orientation) * Matrix4x4.CreateTranslation(pose.Position),
            out var inverse) ? inverse : Matrix4x4.Identity;

    /// <summary>The frame's pose with its bounds resting on the plane through <paramref name="point"/>.</summary>
    /// <param name="point">The world-space point on the surface the bounds' base is centred on.</param>
    /// <param name="normal">The unit surface normal.</param>
    /// <param name="align">True turns the frame's up axis onto the normal; false keeps its orientation and rests it on a level plane.</param>
    public Transform Place(Vector3 point, Vector3 normal, bool align)
    {
        var up = align ? normal : Mathf.Up;
        var orientation = align
            ? Quaternion.Normalize(ModelPlacement.Between(Vector3.Transform(Mathf.Up, frame.Orientation), normal)
                * frame.Orientation)
            : frame.Orientation;
        var lowest = 0f;
        if (corners.Length > 0)
        {
            lowest = corners.Min(corner => Vector3.Dot(up, Vector3.Transform(corner, orientation)));
        }

        var offset = Vector3.Transform(centre, orientation);
        var sideways = offset - (up * Vector3.Dot(up, offset));
        return frame with { Position = point - sideways - (up * lowest), Orientation = orientation };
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

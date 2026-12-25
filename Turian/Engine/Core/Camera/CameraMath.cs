namespace Turian.Engine.Core;

/// <summary>
/// Screen-space/world-space conversions shared by anything that needs to reason about what a
/// camera sees: the transform gizmo's hit-testing and viewport object picking both need a world
/// ray from a screen point, and both need it to work for orthographic cameras, whose rays are
/// parallel rather than emanating from the camera position.
/// </summary>
public static class CameraMath
{
    /// <summary>
    /// Unprojects a normalized-device-coordinate point at a given depth into world space.
    /// </summary>
    /// <param name="camera">The camera whose view/projection matrices define the mapping.</param>
    /// <param name="ndcX">X in [-1, 1].</param>
    /// <param name="ndcY">Y in [-1, 1].</param>
    /// <param name="ndcZ">Depth in [0, 1]: 0 is the near plane, 1 is the far plane.</param>
    public static Vector3 Unproject(ICamera camera, float ndcX, float ndcY, float ndcZ)
    {
        ArgumentNullException.ThrowIfNull(camera);

        var v = new Vector4(ndcX, ndcY, ndcZ, 1f);
        _ = Matrix4x4.Invert(camera.GetProjectionMatrix(), out var projInv);
        _ = Matrix4x4.Invert(camera.GetViewMatrix(), out var viewInv);
        v = Vector4.Transform(v, projInv);
        v = Vector4.Transform(v, viewInv);
        if (MathF.Abs(v.W) > float.Epsilon)
        {
            v /= v.W;
        }

        return new Vector3(v.X, v.Y, v.Z);
    }

    /// <summary>
    /// Builds the world-space ray a screen point casts from <paramref name="camera"/>. Unprojects
    /// the point at two depths and derives origin and direction from those, which stays correct
    /// for both perspective (rays emanate from the camera) and orthographic cameras (rays are
    /// parallel to <see cref="ICamera.Front"/>) — unprojecting the camera position alone cannot
    /// express the orthographic case.
    /// </summary>
    /// <param name="camera">The camera the screen point is viewed through.</param>
    /// <param name="screenPos">Pointer position in viewport pixels.</param>
    /// <param name="viewportSize">Viewport size in pixels.</param>
    /// <returns><c>null</c> when the viewport has no area or the near/far points coincide.</returns>
    public static Ray? ScreenPointToRay(ICamera camera, Vector2 screenPos, Vector2 viewportSize)
    {
        ArgumentNullException.ThrowIfNull(camera);
        if (viewportSize.X <= 0f || viewportSize.Y <= 0f)
        {
            return null;
        }

        var ndcX = (screenPos.X / viewportSize.X * 2f) - 1f;
        var ndcY = (screenPos.Y / viewportSize.Y * 2f) - 1f;

        var near = Unproject(camera, ndcX, ndcY, 0f);
        var far = Unproject(camera, ndcX, ndcY, 1f);
        var direction = far - near;
        return direction.LengthSquared() < 1e-9f ? null : new Ray(near, Vector3.Normalize(direction));
    }

    /// <summary>
    /// Finds where a perspective camera must stand so that all points appear, as large as possible, inside a free part
    /// of the screen, such as the area a HUD leaves uncovered.
    /// </summary>
    /// <param name="points">World points to fit, such as the corners of a box. A single point gives no distance.</param>
    /// <param name="orientation">The camera's world orientation.</param>
    /// <param name="fieldOfView">The vertical field of view in radians.</param>
    /// <param name="aspect">The screen's width divided by its height.</param>
    /// <param name="area">The free part of the screen in 0-to-1 coordinates from the top-left.</param>
    /// <returns>The camera's world position.</returns>
    /// <exception cref="ArgumentException">There are no points, or the area is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The field of view or aspect is invalid.</exception>
    public static Vector3 FramePoints(IReadOnlyList<Vector3> points, Quaternion orientation, float fieldOfView,
        float aspect, SafeAreaRect area)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fieldOfView);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(fieldOfView, MathF.PI);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aspect);
        if (points.Count == 0)
        {
            throw new ArgumentException("At least one point is required.", nameof(points));
        }

        if (!(area.Width > 0f && area.Height > 0f))
        {
            throw new ArgumentException("The area must have a positive size.", nameof(area));
        }

        // Same axes as CameraComponent.
        var right = Vector3.Transform(-Vector3.UnitX, orientation);
        var up = Vector3.Transform(Vector3.UnitY, orientation);
        var front = Vector3.Transform(Vector3.UnitZ, orientation);

        // The area's edges as view-plane slopes: x to the right, y up.
        var tanV = MathF.Tan(fieldOfView / 2f);
        var tanH = tanV * aspect;
        var left = ((2f * area.X) - 1f) * tanH;
        var rightEdge = ((2f * (area.X + area.Width)) - 1f) * tanH;
        var top = (1f - (2f * area.Y)) * tanV;
        var bottom = (1f - (2f * (area.Y + area.Height))) * tanV;

        float minLeft = float.MaxValue, maxRight = float.MinValue, minBottom = float.MaxValue, maxTop = float.MinValue;
        foreach (var point in points)
        {
            var x = Vector3.Dot(point, right);
            var y = Vector3.Dot(point, up);
            var z = Vector3.Dot(point, front);
            minLeft = MathF.Min(minLeft, x - (left * z));
            maxRight = MathF.Max(maxRight, x - (rightEdge * z));
            minBottom = MathF.Min(minBottom, y - (bottom * z));
            maxTop = MathF.Max(maxTop, y - (top * z));
        }

        // The furthest forward the camera can be while both pairs of edges still hold every point.
        var depth = MathF.Min((minLeft - maxRight) / (rightEdge - left), (minBottom - maxTop) / (top - bottom));
        var centreX = (maxRight + (rightEdge * depth) + minLeft + (left * depth)) / 2f;
        var centreY = (maxTop + (top * depth) + minBottom + (bottom * depth)) / 2f;
        return (right * centreX) + (up * centreY) + (front * depth);
    }
}

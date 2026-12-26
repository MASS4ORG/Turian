namespace Turian.Editor.Core;

/// <summary>
/// The camera of an asset preview: it orbits the framed subject, zooms and pans relative to it, and keeps the
/// user's view when the subject is reframed.
/// </summary>
public sealed class PreviewOrbit
{
    const float defaultYaw = 150f * (MathF.PI / 180f);
    const float defaultPitch = -12f * (MathF.PI / 180f);
    const float maxPitch = 85f * (MathF.PI / 180f);
    const float radiansPerPixel = 0.01f;
    const float zoomPerNotch = 0.1f;
    const float minZoom = 0.2f;
    const float maxZoom = 4f;

    Vector3 center;
    float radius = 1f;

    // Both in units of the framed radius and distance, so they survive a reframe.
    Vector3 pan;
    float zoom = 1f;

    /// <summary>Gets the camera's yaw in radians; the default faces a +Z forward model from three quarters.</summary>
    public float Yaw { get; private set; } = defaultYaw;

    /// <summary>Gets the camera's pitch in radians; negative looks down.</summary>
    public float Pitch { get; private set; } = defaultPitch;

    /// <summary>Gets the distance to the subject as a multiple of the framed distance.</summary>
    public float Zoom => zoom;

    /// <summary>Gets the point the camera looks at.</summary>
    public Vector3 Pivot => center + pan * radius;

    /// <summary>Aims at a subject, keeping the current view angles, zoom and pan.</summary>
    /// <param name="bounds">The subject's bounds; empty ones are ignored.</param>
    public void Frame(Bounds bounds)
    {
        if (bounds.IsEmpty)
        {
            return;
        }

        center = bounds.Center;
        var half = bounds.Size.Length() * 0.5f;
        radius = half < 0.001f ? 1f : half;
    }

    /// <summary>Returns to the default view.</summary>
    public void Reset()
    {
        Yaw = defaultYaw;
        Pitch = defaultPitch;
        zoom = 1f;
        pan = Vector3.Zero;
    }

    /// <summary>Turns around the subject by a pointer drag; the subject follows the pointer.</summary>
    /// <param name="delta">The pointer travel in pixels.</param>
    public void Orbit(Vector2 delta)
    {
        Yaw = MathF.IEEERemainder(Yaw - delta.X * radiansPerPixel, MathF.Tau);
        Pitch = Math.Clamp(Pitch - delta.Y * radiansPerPixel, -maxPitch, maxPitch);
    }

    /// <summary>Moves towards the subject for a positive wheel delta, away for a negative one.</summary>
    /// <param name="delta">The wheel delta in notches.</param>
    public void ZoomBy(float delta) => zoom = Math.Clamp(zoom * MathF.Pow(1f - zoomPerNotch, delta), minZoom, maxZoom);

    /// <summary>Slides the subject with a pointer drag.</summary>
    /// <param name="delta">The pointer travel in pixels.</param>
    /// <param name="camera">The camera this orbit was applied to.</param>
    /// <param name="viewportHeight">The preview's height in pixels.</param>
    public void Pan(Vector2 delta, EditorCamera camera, float viewportHeight)
    {
        ArgumentNullException.ThrowIfNull(camera);
        if (viewportHeight <= 0f)
        {
            return;
        }

        var perPixel = 2f * Vector3.Distance(camera.Position, Pivot) * MathF.Tan(camera.FieldOfView * 0.5f)
                       / viewportHeight;
        pan += (camera.Up * delta.Y - camera.Right * delta.X) * (perPixel / radius);
    }

    /// <summary>Places a camera on this view, with clip planes that follow the subject's size.</summary>
    /// <param name="camera">The preview's camera.</param>
    /// <param name="aspect">The preview's width over its height.</param>
    public void Apply(EditorCamera camera, float aspect)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var framed = radius / (MathF.Tan(camera.FieldOfView * 0.5f) * Math.Clamp(aspect, 0.1f, 1f));
        var distance = framed * zoom;
        camera.SetYawPitch(Yaw, Pitch);
        camera.Position = Pivot - camera.Front * distance;

        // Models come in metres or centimetres; a near plane that follows the distance keeps the depth precision.
        camera.NearPlane = distance * 0.01f;
        camera.FarPlane = (distance + radius * 2f) * 1.5f;
    }
}

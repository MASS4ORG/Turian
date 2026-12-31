namespace Turian.Engine.Core;

/// <summary>
/// The depth convention of camera views: 1 at the near plane and 0 infinitely far, so a float depth buffer keeps
/// distant surfaces apart. Shadow maps and probe captures keep 0 near and 1 far.
/// </summary>
public static class ReversedDepth
{
    /// <summary>The depth of nothing: what a camera's depth attachment is cleared to.</summary>
    public const float Far = 0f;

    /// <summary>
    /// The projection shaders draw a camera with, from the camera's own 0 to 1 projection. A perspective one loses
    /// its far plane, which culling still applies.
    /// </summary>
    public static Matrix4x4 From(Matrix4x4 projection)
    {
        if (MathF.Abs(projection.M34) > 0.5f)
        {
            var near = projection.M43 / projection.M33;
            (projection.M13, projection.M23, projection.M33, projection.M43) = (0f, 0f, 0f, near);
        }
        else
        {
            (projection.M13, projection.M23, projection.M33, projection.M43) =
                (-projection.M13, -projection.M23, -projection.M33, 1f - projection.M43);
        }

        return projection;
    }
}

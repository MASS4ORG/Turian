namespace Turian.Engine.Core;

/// <summary>The part of a node's local transform an <see cref="AnimationTrack"/> animates.</summary>
public enum AnimationTarget : byte
{
    /// <summary>The position; three values a key.</summary>
    Position,

    /// <summary>The orientation; a quaternion's X, Y, Z and W a key.</summary>
    Orientation,

    /// <summary>The scale; three values a key.</summary>
    Scale,
}

/// <summary>How a value between two keys is found, with the meaning glTF 2.0 gives each mode.</summary>
public enum AnimationInterpolation : byte
{
    /// <summary>The earlier key holds until the next one.</summary>
    Step,

    /// <summary>Vectors interpolate linearly and orientations spherically, along the shorter arc.</summary>
    Linear,

    /// <summary>A Hermite spline; each key stores its in-tangent, value and out-tangent.</summary>
    CubicSpline,
}

/// <summary>The keys of one animated property, held in the arrays of the <see cref="AnimationClipAsset"/> that owns it.</summary>
/// <param name="Node">The node's index in the clip's skeleton.</param>
/// <param name="Target">The animated part of the node's local transform.</param>
/// <param name="Interpolation">How values between keys are found.</param>
/// <param name="KeyCount">The number of keys, at least one.</param>
/// <param name="TimeStart">The index of the first key time in <see cref="AnimationClipAsset.Times"/>.</param>
/// <param name="ValueStart">The index of the first key value in <see cref="AnimationClipAsset.Values"/>.</param>
public readonly record struct AnimationTrack(
    int Node,
    AnimationTarget Target,
    AnimationInterpolation Interpolation,
    int KeyCount,
    int TimeStart,
    int ValueStart);

/// <summary>
/// The keys of one morph target's weight, held in the arrays of the <see cref="AnimationClipAsset"/> that owns it; one
/// value a key.
/// </summary>
/// <param name="Node">The mesh node's index in the clip's skeleton.</param>
/// <param name="Target">The morph target's name, which finds it on the animated mesh.</param>
/// <param name="Interpolation">How values between keys are found.</param>
/// <param name="KeyCount">The number of keys, at least one.</param>
/// <param name="TimeStart">The index of the first key time in <see cref="AnimationClipAsset.Times"/>.</param>
/// <param name="ValueStart">The index of the first key value in <see cref="AnimationClipAsset.Values"/>.</param>
public readonly record struct MorphTrack(
    int Node,
    string Target,
    AnimationInterpolation Interpolation,
    int KeyCount,
    int TimeStart,
    int ValueStart);

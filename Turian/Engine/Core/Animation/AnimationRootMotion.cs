namespace Turian.Engine.Core;

/// <summary>What an animator does with the travel and turning of its clips' hips.</summary>
public enum RootMotionMode
{
    /// <summary>The hips move as authored and the node stays.</summary>
    None,

    /// <summary>The motion is taken off the hips and moves the animator's node.</summary>
    Apply,

    /// <summary>The motion is taken off the hips and only reported, for a character controller to apply.</summary>
    Manual,
}

/// <summary>One frame's root motion in the space of the animator's node.</summary>
/// <param name="Position">The travel, in the node's unscaled axes.</param>
/// <param name="Rotation">The turn about the node's up axis.</param>
[PublicAPI]
public readonly record struct RootMotionDelta(Vector3 Position, Quaternion Rotation);

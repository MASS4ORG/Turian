namespace Turian.Engine.Core;

/// <summary>One morph target weight an <see cref="AnimationPose"/> holds.</summary>
/// <param name="Node">The mesh node's index in the pose's skeleton.</param>
/// <param name="Name">The target's name.</param>
/// <param name="Rest">The weight when nothing animates it.</param>
[PublicAPI]
public readonly record struct MorphChannel(int Node, string Name, float Rest);

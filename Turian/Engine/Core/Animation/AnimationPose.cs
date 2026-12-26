namespace Turian.Engine.Core;

/// <summary>The local transform of every node of a skeleton, kept in arrays so it can be reused each frame.</summary>
[PublicAPI]
public sealed class AnimationPose
{
    /// <summary>Makes a pose for a skeleton of <paramref name="count"/> nodes.</summary>
    /// <param name="count">The number of nodes.</param>
    public AnimationPose(int count)
    {
        Positions = new Vector3[count];
        Orientations = new Quaternion[count];
        Scales = new Vector3[count];
        Driven = new bool[count];
    }

    /// <summary>Gets the number of nodes.</summary>
    public int Count => Positions.Length;

    /// <summary>Gets each node's position relative to its parent.</summary>
    public Vector3[] Positions { get; }

    /// <summary>Gets each node's orientation relative to its parent.</summary>
    public Quaternion[] Orientations { get; }

    /// <summary>Gets each node's scale relative to its parent.</summary>
    public Vector3[] Scales { get; }

    /// <summary>
    /// Gets which nodes something animates. Only those are written to the scene, so whatever fills a pose must mark
    /// them.
    /// </summary>
    public bool[] Driven { get; }

    /// <summary>Gets or sets one node's local transform.</summary>
    /// <param name="node">The node's index.</param>
    public Transform this[int node]
    {
        get => new() { Position = Positions[node], Orientation = Orientations[node], Scale = Scales[node] };
        set
        {
            Positions[node] = value.Position;
            Orientations[node] = value.Orientation;
            Scales[node] = value.Scale;
        }
    }

    /// <summary>Puts every node at its rest transform, with none driven.</summary>
    /// <param name="skeleton">The skeleton the pose belongs to.</param>
    public void Reset(SkeletonAsset skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        for (var i = 0; i < Count; i++)
        {
            this[i] = skeleton.Rest[i];
        }

        Array.Clear(Driven);
    }

    /// <summary>Copies another pose of the same skeleton.</summary>
    /// <param name="other">The pose to copy.</param>
    public void CopyFrom(AnimationPose other)
    {
        ArgumentNullException.ThrowIfNull(other);
        other.Positions.CopyTo(Positions, 0);
        other.Orientations.CopyTo(Orientations, 0);
        other.Scales.CopyTo(Scales, 0);
        other.Driven.CopyTo(Driven, 0);
    }

    /// <summary>Moves this pose towards another, along the shorter arc for orientations.</summary>
    /// <param name="other">A pose of the same skeleton.</param>
    /// <param name="weight">0 keeps this pose; 1 takes the other one.</param>
    public void Blend(AnimationPose other, float weight)
    {
        ArgumentNullException.ThrowIfNull(other);
        for (var i = 0; i < Count; i++)
        {
            Positions[i] = Vector3.Lerp(Positions[i], other.Positions[i], weight);
            Orientations[i] = Quaternion.Lerp(Orientations[i], other.Orientations[i], weight);
            Scales[i] = Vector3.Lerp(Scales[i], other.Scales[i], weight);
            Driven[i] |= other.Driven[i];
        }
    }
}

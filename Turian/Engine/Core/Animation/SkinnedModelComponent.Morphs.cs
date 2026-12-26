namespace Turian.Engine.Core;

public partial class SkinnedModelComponent
{
    /// <summary>
    /// Gets or sets the weight of each morph target of the mesh; a target past the end keeps the mesh's default.
    /// </summary>
    public List<float> MorphWeights { get; set; } = [];

    /// <summary>Gets the names of the mesh's morph targets, in weight order.</summary>
    [JsonIgnore, Hide]
    public IReadOnlyList<string> MorphTargetNames => ResolvedMesh?.MorphTargetNames ?? [];

    /// <summary>Gets the weight a morph target has on screen.</summary>
    /// <param name="index">The target's index.</param>
    /// <exception cref="ArgumentOutOfRangeException">The mesh has no such target.</exception>
    public float GetMorphWeight(int index)
    {
        CheckTarget(index);
        return index < MorphWeights.Count ? MorphWeights[index] : DefaultMorphWeight(index);
    }

    /// <summary>Sets the weight of a morph target.</summary>
    /// <param name="index">The target's index.</param>
    /// <param name="weight">Zero leaves the mesh as it is; one applies the whole target.</param>
    /// <exception cref="ArgumentOutOfRangeException">The mesh has no such target.</exception>
    public void SetMorphWeight(int index, float weight)
    {
        CheckTarget(index);
        while (MorphWeights.Count <= index)
        {
            MorphWeights.Add(DefaultMorphWeight(MorphWeights.Count));
        }

        MorphWeights[index] = weight;
    }

    /// <summary>Gets the index of a morph target by its name in the model file.</summary>
    /// <param name="name">The target's name.</param>
    /// <exception cref="ArgumentException">The mesh has no target of that name; the message lists those it has.</exception>
    public int MorphTargetIndex(string name) =>
        TryGetMorphTargetIndex(name, out var index)
            ? index
            : throw new ArgumentException(
                $"No morph target '{name}'; the mesh has: {string.Join(", ", MorphTargetNames)}.", nameof(name));

    /// <summary>Gets the index of a morph target by name, when the mesh has it.</summary>
    /// <param name="name">The target's name.</param>
    /// <param name="index">The index, or -1.</param>
    public bool TryGetMorphTargetIndex(string name, out int index)
    {
        var names = MorphTargetNames;
        for (index = 0; index < names.Count; index++)
        {
            if (string.Equals(names[index], name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        index = -1;
        return false;
    }

    internal float DefaultMorphWeight(int index) =>
        ResolvedMesh?.MorphTargetWeights is { } defaults && index < defaults.Count ? defaults[index] : 0;

    // The weight the renderer applies; a target the component knows nothing about rests at zero.
    internal float AppliedMorphWeight(int index)
    {
        var weight = index < MorphWeights.Count ? MorphWeights[index] : DefaultMorphWeight(index);
        return float.IsFinite(weight) ? weight : 0;
    }

    // Without mesh metadata the count is unknown, so only negative indices are refused.
    void CheckTarget(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var count = MorphTargetNames.Count;
        if (count > 0)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, count);
        }
    }
}

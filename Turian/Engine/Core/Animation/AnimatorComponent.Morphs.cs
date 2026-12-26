namespace Turian.Engine.Core;

public partial class AnimatorComponent
{
    // The component and target index behind each morph channel of the poses.
    readonly List<(SkinnedModelComponent Component, int Index)> morphTargets = [];

    MorphChannel[] BindMorphs()
    {
        morphTargets.Clear();
        List<MorphChannel> channels = [];
        for (var node = 0; node < bound.Length; node++)
        {
            if (bound[node]?.GetComponent<SkinnedModelComponent>() is not { } component)
            {
                continue;
            }

            var names = component.MorphTargetNames;
            for (var i = 0; i < names.Count; i++)
            {
                morphTargets.Add((component, i));
                channels.Add(new(node, names[i], component.DefaultMorphWeight(i)));
            }
        }

        return [.. channels];
    }

    // As with nodes, a weight that stopped being driven is written once more, at rest.
    void WriteMorphWeights(AnimationPose now, AnimationPose before)
    {
        for (var i = 0; i < morphTargets.Count; i++)
        {
            var (component, index) = morphTargets[i];
            if ((now.MorphDriven[i] || before.MorphDriven[i]) && !component.IsDestroyed
                && index < component.MorphTargetNames.Count)
            {
                component.SetMorphWeight(index, now.MorphWeights[i]);
            }
        }
    }
}

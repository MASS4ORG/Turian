namespace Turian.Engine.Core;

public sealed partial class AnimationRetargeter
{
    // How far a bone may point from its counterpart, as a cosine, for two models to count as one rig.
    const float sameDirection = 0.9f;

    // The rigs differ only in proportions: joint turns carry over as they are, whatever pose either file rests in.
    readonly bool sameRig;
    readonly Transform targetHipsParent;

    // In model space, because files of one rig may differ in units above the hips.
    static float LegLength(SkeletonAsset skeleton, Transform[] rest)
    {
        var length = 0f;
        foreach (var bone in (ReadOnlySpan<HumanoidBone>)
                 [HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot])
        {
            var node = Node(skeleton, bone);
            length += Vector3.Distance(rest[node].Position, rest[skeleton.Parents[node]].Position);
        }

        return length;
    }

    // Compares what posing does not change: names, hierarchy and where each bone sits in its parent's axes.
    bool SharesRig(Transform[] sourceRest, Transform[] targetRest)
    {
        if (!source.IsHumanoid || !target.IsHumanoid)
        {
            return false;
        }

        for (var bone = 0; bone < Math.Max(source.Humanoid.Count, target.Humanoid.Count); bone++)
        {
            var from = Node(source, (HumanoidBone)bone);
            var to = Node(target, (HumanoidBone)bone);
            if (from < 0 && to < 0)
            {
                continue;
            }

            if (from < 0 || to < 0 || source.Names[from] != target.Names[to])
            {
                return false;
            }

            var fromParent = source.Parents[from];
            var toParent = target.Parents[to];
            if (bone == (int)HumanoidBone.Hips)
            {
                var a = fromParent < 0 ? Quaternion.Identity : sourceRest[fromParent].Orientation;
                var b = toParent < 0 ? Quaternion.Identity : targetRest[toParent].Orientation;
                if (MathF.Abs(Quaternion.Dot(a, b)) < 0.999f)
                {
                    return false;
                }
            }
            else if (fromParent < 0 || toParent < 0 || source.Names[fromParent] != target.Names[toParent]
                     || !SameDirection(source.Rest[from].Position, target.Rest[to].Position))
            {
                return false;
            }
        }

        return LegLength(source, sourceRest) > 0 && LegLength(target, targetRest) > 0;
    }

    // Exporters put axis and unit conversions above the hips, so those nodes are not one-to-one.
    void KeepBelowHips()
    {
        var below = new bool[map.Length];
        for (var i = 0; i < map.Length; i++)
        {
            var parent = target.Parents[i];
            below[i] = parent >= 0 && (parent == targetHips || below[parent]);
            if (!below[i])
            {
                map[i] = -1;
            }
        }
    }

    static bool SameDirection(Vector3 a, Vector3 b)
    {
        var lengths = a.Length() * b.Length();
        return !(lengths > 0) || Vector3.Dot(a, b) >= sameDirection * lengths;
    }

    void ApplySameRig(AnimationPose from, AnimationPose to)
    {
        var hips = Transform.Identity;
        var moved = false;
        for (var node = sourceHips; node >= 0; node = source.Parents[node])
        {
            hips = hips.AddParent(from[node]);
            moved |= from.Driven[node];
        }

        if (moved)
        {
            var local = (hips with { Position = hips.Position * hipRatio }).RemoveParent(targetHipsParent);
            to[targetHips] = local with { Scale = target.Rest[targetHips].Scale };
            to.Driven[targetHips] = true;
        }

        for (var i = 0; i < map.Length; i++)
        {
            if (map[i] < 0 || !from.Driven[map[i]])
            {
                continue;
            }

            to[i] = target.Rest[i] with { Orientation = from.Orientations[map[i]] };
            to.Driven[i] = true;
        }
    }
}

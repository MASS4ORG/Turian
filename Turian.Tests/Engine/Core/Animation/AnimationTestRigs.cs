namespace Turian.Tests;

/// <summary>Builds the skeletons, clips and scene nodes the animation tests share.</summary>
static class AnimationTestRigs
{
    public static SkeletonAsset Skeleton(IReadOnlyList<string> names, IReadOnlyList<int> parents,
        IReadOnlyList<Transform>? rest = null) => new()
        {
            Names = [.. names],
            Parents = [.. parents],
            Rest = rest is null ? [.. names.Select(static _ => Transform.Identity)] : [.. rest],
            Humanoid = HumanoidMapper.Detect(names, parents),
        };

    // Each entry is "depth:name", in depth-first order.
    public static (string[] Names, int[] Parents) Tree(string rig)
    {
        var entries = rig.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(static entry => entry.Split(':', 2))
            .ToArray();
        var names = new string[entries.Length];
        var parents = new int[entries.Length];
        var stack = new List<int>();
        for (var i = 0; i < entries.Length; i++)
        {
            var depth = int.Parse(entries[i][0], CultureInfo.InvariantCulture);
            stack.RemoveRange(depth, stack.Count - depth);
            parents[i] = depth == 0 ? -1 : stack[depth - 1];
            names[i] = entries[i][1];
            stack.Add(i);
        }

        return (names, parents);
    }

    public static AnimationClipAsset Clip(params (int Node, AnimationTarget Target, AnimationInterpolation Mode,
        float[] Times, float[] Values)[] tracks)
    {
        var times = new List<float>();
        var values = new List<float>();
        var built = new List<AnimationTrack>();
        foreach (var track in tracks)
        {
            built.Add(new AnimationTrack(track.Node, track.Target, track.Mode, track.Times.Length, times.Count,
                values.Count));
            times.AddRange(track.Times);
            values.AddRange(track.Values);
        }

        return new AnimationClipAsset
        {
            Name = "clip",
            Duration = times.Count == 0 ? 0 : times.Max(),
            Tracks = [.. built],
            Times = [.. times],
            Values = [.. values],
        };
    }

    // A clip holding one node at a position for a second.
    public static AnimationClipAsset Hold(int node, float x) => Clip((node, AnimationTarget.Position,
        AnimationInterpolation.Linear, [0f, 1f], [x, 0, 0, x, 0, 0]));

    public static (Node Root, AnimatorComponent Animator) Scene(SkeletonAsset skeleton)
    {
        var root = new Node { Name = "Model" };
        var nodes = new List<Node>();
        for (var i = 0; i < skeleton.Names.Count; i++)
        {
            var node = new Node { Name = skeleton.Names[i], Transform = skeleton.Rest[i] };
            nodes.Add(node);
            (skeleton.Parents[i] < 0 ? root : nodes[skeleton.Parents[i]]).Children.Add(node);
        }

        var animator = new AnimatorComponent { SkeletonInstance = skeleton };
        root.AddComponent(animator);
        return (root, animator);
    }
}

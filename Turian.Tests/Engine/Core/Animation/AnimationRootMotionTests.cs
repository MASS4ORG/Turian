using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks taking the hips' travel and turning off the pose, and the blending of poses.</summary>
public class AnimationRootMotionTests
{
    // "offset" stands between the animator's node and the moving node, turned a quarter and doubled.
    static readonly Transform offset = new()
    {
        Position = new(0, 0, 3),
        Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
        Scale = new(2),
    };

    static (Node Root, AnimatorComponent Animator, Node Hips) Rig()
    {
        var skeleton = Skeleton(["offset", "hips"], [-1, 0], [offset, Transform.Identity]);
        var (root, animator) = Scene(skeleton);
        return (root, animator, root.Children[0].Children[0]);
    }

    // Travels one unit along the parent's X (two along the character's -Z) and rises one unit, each second.
    static AnimationClipAsset Walk() => Clip((1, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 1f],
        [0, 0, 0, 1, 1, 0]));

    static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");

    /// <summary>Apply moves the node by the travel, leaves the hips over their rest, and keeps their height.</summary>
    [Fact]
    public void ApplyMovesTheNodeAcrossLoops()
    {
        var (root, animator, hips) = Rig();
        animator.RootMotionMode = RootMotionMode.Apply;
        animator.Play(Walk());

        animator.Advance(0.75f);
        Near(new(0, 0, -1.5f), root.Position);
        Near(new(0, 0.75f, 0), hips.Position);
        animator.Advance(2.5f);
        Near(new(0, 0, -6.5f), root.Position);
        Near(new(0, 0.25f, 0), hips.Position);
    }

    /// <summary>Manual only reports, vertical travel is opt-in, and None leaves the clip as authored.</summary>
    [Fact]
    public void ManualReportsAndNoneDoesNothing()
    {
        var (root, animator, hips) = Rig();
        animator.RootMotionMode = RootMotionMode.Manual;
        animator.RootMotionVertical = true;
        animator.Play(Walk());
        animator.Advance(0.5f);
        Near(new(0, 1, -1), animator.RootMotionDelta.Position);
        Near(Vector3.Zero, hips.Position);
        Near(Vector3.Zero, root.Position);

        animator.RootMotionMode = RootMotionMode.None;
        animator.Advance(0.25f);
        Near(Vector3.Zero, animator.RootMotionDelta.Position);
        Near(new(0.75f, 0.75f, 0), hips.Position);
    }

    /// <summary>Turning goes to the node, and the posed hips end where the authored clip puts them.</summary>
    [Fact]
    public void TurningKeepsTheAuthoredWorldPose()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var clip = Clip(
            (1, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 1f], [1, 0, 0, 3, 0, 1]),
            (1, AnimationTarget.Orientation, AnimationInterpolation.Linear, [0f, 1f],
                [0, 0, 0, 1, turn.X, turn.Y, turn.Z, turn.W]));
        var (_, authored, expected) = Rig();
        authored.Play(clip);
        var (root, animator, hips) = Rig();
        animator.RootMotionMode = RootMotionMode.Apply;
        animator.Play(clip);

        authored.Advance(0);
        animator.Advance(0);
        var first = hips.GlobalTransform;
        var start = expected.GlobalTransform;
        authored.Advance(0.8f);
        animator.Advance(0.3f);
        animator.Advance(0.5f);

        Near(expected.GlobalTransform.Position - start.Position, hips.GlobalTransform.Position - first.Position);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(expected.GlobalTransform.Orientation,
            hips.GlobalTransform.Orientation)), 1e-4f);
        Assert.False(root.Orientation.IsIdentity);
    }

    /// <summary>A cross-fade weighs each clip's travel.</summary>
    [Fact]
    public void CrossFadesWeighTheTravel()
    {
        var (root, animator, _) = Rig();
        animator.RootMotionMode = RootMotionMode.Apply;
        animator.Play(Walk());
        animator.Advance(0.25f);
        root.Position = Vector3.Zero;

        animator.CrossFade(Hold(1, 0), 1);
        animator.Advance(0.5f);

        Near(new(0, 0, -0.5f), root.Position);
    }

    /// <summary>Retargeted travel is scaled by the leg-length ratio.</summary>
    [Fact]
    public void RetargetedTravelScalesWithTheCharacter()
    {
        var source = AnimationRetargeterTests.Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        var target = AnimationRetargeterTests.Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 2, 2);
        var hips = source.Names.IndexOf("Hips");
        var rest = source.Rest[hips].Position;
        var end = rest + Vector3.UnitZ;
        var clip = Clip((hips, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 1f],
            [rest.X, rest.Y, rest.Z, end.X, end.Y, end.Z]));
        clip.SkeletonInstance = source;
        var (root, animator) = Scene(target);
        animator.RootMotionMode = RootMotionMode.Apply;
        animator.Play(clip);

        animator.Advance(1);

        Assert.Equal(2, root.Position.Length(), 1e-3f);
    }

    /// <summary>Weighted poses average, rotations on opposite hemispheres agree, and masks exclude nodes.</summary>
    [Fact]
    public void PosesBlendByWeightAndMask()
    {
        var skeleton = Skeleton(["a", "b"], [-1, 0]);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        var first = new AnimationPose(2);
        var second = new AnimationPose(2);
        first.Reset(skeleton);
        second.Reset(skeleton);
        first.Orientations[0] = turn;
        second.Orientations[0] = -turn;
        second.Positions[0] = new(4, 0, 0);
        second.Positions[1] = new(8, 0, 0);
        second.Driven[0] = true;
        var mixed = new AnimationPose(2);

        mixed.BeginBlend();
        mixed.Accumulate(first, 1);
        mixed.Accumulate(second, 3, [1, 0]);
        mixed.EndBlend(skeleton);

        Near(new(3, 0, 0), mixed.Positions[0]);
        Near(Vector3.Zero, mixed.Positions[1]);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(turn, mixed.Orientations[0])), 1e-5f);
        Assert.True(mixed.Driven[0]);

        first.Blend(second, 0.5f, [0, 1]);
        Near(Vector3.Zero, first.Positions[0]);
        Near(new(4, 0, 0), first.Positions[1]);
    }
}

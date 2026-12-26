using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks playback, fading and the game loop's driving of animators.</summary>
[Collection(SerialTests.Name)]
public class AnimatorComponentTests
{
    static SkeletonAsset Bones() => Skeleton(["a", "b"], [-1, 0]);

    /// <summary>Time advances by speed, wraps when looping and holds when not.</summary>
    [Fact]
    public void PlaybackFollowsSpeedAndLoop()
    {
        var (root, animator) = Scene(Bones());
        var clip = Clip((0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 2f], [0, 0, 0, 2, 0, 0]));

        animator.Play(clip);
        animator.Advance(2.5f);
        Assert.Equal(0.5f, root.Children[0].Position.X, 1e-5f);
        Assert.Equal(0.25f, animator.NormalizedTime, 1e-5f);

        animator.Loop = false;
        animator.Advance(9);
        Assert.Equal(2, root.Children[0].Position.X, 1e-5f);
        Assert.False(animator.IsPlaying);

        animator.Speed = -1;
        animator.Advance(0.5f);
        Assert.True(animator.IsPlaying);
        Assert.Equal(1.5f, animator.Time, 1e-5f);

        animator.Pause();
        animator.Advance(1);
        Assert.Equal(1.5f, animator.Time, 1e-5f);

        animator.Sample(1);
        Assert.Equal(1, root.Children[0].Position.X, 1e-5f);
        Assert.Same(clip, animator.CurrentClip);
    }

    /// <summary>A fade is half way at half time, and interrupting it continues from the pose on show.</summary>
    [Fact]
    public void CrossFadeBlendsAndCanBeInterrupted()
    {
        var (root, animator) = Scene(Bones());
        var node = root.Children[0];
        animator.Play(Hold(0, 2));
        animator.Advance(0.1f);

        animator.CrossFade(Hold(0, 6), 1);
        animator.Advance(0.5f);
        Assert.Equal(4, node.Position.X, 1e-5f);

        animator.CrossFade(Hold(0, 10), 1);
        animator.Advance(0);
        Assert.Equal(4, node.Position.X, 1e-5f);
        animator.Advance(0.5f);
        Assert.Equal(7, node.Position.X, 1e-5f);
        animator.Advance(0.6f);
        Assert.Equal(10, node.Position.X, 1e-5f);
    }

    /// <summary>Only animated nodes are written, and a node the next clip leaves alone returns to rest once.</summary>
    [Fact]
    public void UnanimatedNodesAreLeftAlone()
    {
        var (root, animator) = Scene(Bones());
        var first = root.Children[0];
        var second = first.Children[0];
        second.Position = Vector3.UnitY;
        animator.Play(Hold(0, 2));
        animator.Advance(0.1f);
        Assert.Equal(Vector3.UnitY, second.Position);

        animator.Play(Hold(1, 3));
        animator.Advance(0.1f);
        Assert.Equal(Vector3.Zero, first.Position);
        first.Position = Vector3.UnitZ;
        animator.Advance(0.1f);
        Assert.Equal(Vector3.UnitZ, first.Position);
    }

    /// <summary>A reference that cannot be loaded leaves the nodes alone.</summary>
    [Fact]
    public void MissingClipsChangeNothing()
    {
        var (root, animator) = Scene(Bones());
        root.Children[0].Position = Vector3.UnitY;
        animator.Clip = new AssetReference<AnimationClipAsset>(Guid.NewGuid());

        animator.Advance(0.1f);
        animator.Play(animator.Clip);
        animator.Advance(0.1f);

        Assert.Null(animator.CurrentClip);
        Assert.Equal(Vector3.UnitY, root.Children[0].Position);
    }

    /// <summary>Steady playback, direct or retargeted, allocates nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SteadyPlaybackAllocatesNothing(bool retargeted)
    {
        var source = AnimationRetargeterTests.Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        var target = retargeted
            ? AnimationRetargeterTests.Humanoid(100, Quaternion.Identity, Quaternion.Identity, 0.7f, 2)
            : source;
        var (_, animator) = Scene(target);
        var clip = Clip((1, AnimationTarget.Orientation, AnimationInterpolation.Linear, [0f, 1f],
            [0, 0, 0, 1, 0, 1, 0, 0]));
        clip.SkeletonInstance = source;
        animator.Play(clip);
        animator.CrossFade(clip, 1000);
        for (var i = 0; i < 100; i++)
        {
            animator.Advance(0.016f);
        }

        Assert.Equal(0, AllocationProbe.Minimum(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                animator.Advance(0.016f);
            }
        }));
    }

    /// <summary>The exported runtime's loop advances animators with the scaled frame time.</summary>
    [Fact]
    public void TheGameLoopDrivesAnimators()
    {
        var project = Directory.CreateTempSubdirectory("turian-animation-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(project, "Assets"));
            using var runtime = GameRuntime.Start(new GamePlayerContext(project, NullLogger.Instance,
                static services => services.BuildServiceProvider()), new BufferedInputSource());
            var (root, animator) = Scene(Bones());
            animator.Play(Clip((0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 2f],
                [0, 0, 0, 2, 0, 0])));
            root.Awake(null);
            runtime.Scenes.AdoptScene(Guid.NewGuid(), root);

            runtime.Ticker.Tick(0.1);
            Assert.Equal(0.1f, root.Children[0].Position.X, 1e-5f);

            runtime.Ticker.TimeScale = 0;
            runtime.Ticker.Tick(0.1);
            Assert.Equal(0.1f, animator.Time, 1e-5f);
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }
}

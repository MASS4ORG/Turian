using MouseButton = Silk.NET.Input.MouseButton;

namespace Turian.Tests;

/// <summary>
/// Tests for the Play worker's frame order: a click pushed for a frame must reach the game UI while rendering,
/// before the ticker clears the input edges.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class PlayWorkerFrameTests
{
    static PlayModeService StartPlaying()
    {
        var root = new Node { Name = "Scene" };
        root.Awake(null);
        var host = Substitute.For<IPlaySceneHost>();
        host.CurrentSceneRoot.Returns(root);
        var play = new PlayModeService(host, new AssetDatabase(), new ServiceCollection().BuildServiceProvider(),
            NullLogger.Instance);
        Assert.True(play.Start());
        return play;
    }

    /// <summary>A mouse down pushed for a frame is still pressed when that frame renders, and cleared once it has ticked.</summary>
    [Fact]
    public void RenderSeesThisFramesClickBeforeTheTickClearsIt()
    {
        var play = StartPlaying();
        try
        {
            play.Input.PushMouseDown(MouseButton.Left);

            var pressedWhileRendering = false;
            var rendered = global::Turian.Editor.CLI.Program.AdvanceWorkerFrame(play, renderRequested: false,
                (_, _) => pressedWhileRendering = play.Input.WasMouseButtonPressed(MouseButton.Left));

            Assert.True(rendered);
            Assert.True(pressedWhileRendering);
            Assert.False(play.Input.WasMouseButtonPressed(MouseButton.Left));
        }
        finally
        {
            play.Stop();
        }
    }
}

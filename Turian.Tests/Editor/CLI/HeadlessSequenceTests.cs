using Turian.Editor.CLI;

namespace Turian.Tests;

/// <summary>Checks the frame-sequence file naming of <c>playmode --out-every</c>.</summary>
public sealed class HeadlessSequenceTests
{
    /// <summary>The frame number is zero-padded and inserted before the extension, next to the base file.</summary>
    [Fact]
    public void SequenceFramePath_InsertsPaddedFrame()
    {
        var path = HeadlessPlay.SequenceFramePath(Path.Combine("a", "b.png"), 42);

        Assert.Equal(Path.Combine("a", "b-00042.png"), path);
    }

    /// <summary>A newly active camera takes the output aspect; the same camera is not resized again.</summary>
    [Fact]
    public void FitCamera_SizesNewCameraOnce()
    {
        var camera = new CameraComponent();

        var sized = HeadlessPlay.FitCamera(camera, null, 1920u, 1080u);

        Assert.Same(camera, sized);
        Assert.Equal(1920f / 1080f, camera.AspectRatio, 0.001f);
        Assert.Same(camera, HeadlessPlay.FitCamera(camera, sized, 640u, 640u));
        Assert.Equal(1920f / 1080f, camera.AspectRatio, 0.001f);
    }
}

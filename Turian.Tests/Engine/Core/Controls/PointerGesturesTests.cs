namespace Turian.Tests;

/// <summary>Gesture recognition driven through a real <see cref="BufferedInputSource"/>.</summary>
public class PointerGesturesTests
{
    static readonly Vector2 Start = new(100, 100);
    static readonly Vector2 Near = new(105, 100);
    static readonly Vector2 Far = new(200, 100);

    readonly BufferedInputSource input = new();
    readonly PointerGestures gestures = new();

    PointerGestureFrame Frame(UiPointerService? ui = null)
    {
        var frame = gestures.Update(input, ui);
        input.NewFrame();
        return frame;
    }

    List<PointerGestureFrame> Drain(int frames = 4) => [.. Enumerable.Range(0, frames).Select(_ => Frame())];

    /// <summary>A touch that begins and ends between two frames is one tap, not one more for the emulated mouse.</summary>
    [Fact]
    public void SubFrameTouchIsOneTap()
    {
        input.PushTouchDown(1, Start);
        input.PushTouchUp(1);

        var frame = Assert.Single(Drain(), static f => f != default);

        Assert.Equal(new PointerGestureFrame(Start, null, null), frame);
    }

    /// <summary>A mouse click counts, including one shorter than a frame.</summary>
    [Fact]
    public void SubFrameClickIsOneTap()
    {
        input.PushMouseMove(Start);
        input.PushMouseDown(SilkMouseButton.Left);
        input.PushMouseUp(SilkMouseButton.Left);

        Assert.Equal(Start, Assert.Single(Drain(), static f => f != default).Tap);
    }

    /// <summary>Movement within the tolerance is still a tap.</summary>
    [Fact]
    public void SmallMovementIsStillATap()
    {
        input.PushTouchDown(1, Start);
        Frame();
        input.PushTouchMove(1, Near);
        Assert.Equal(default, Frame());
        input.PushTouchUp(1);

        Assert.Equal(Near, Frame().Tap);
    }

    /// <summary>Movement past the tolerance drags from the press, and releasing it is no tap.</summary>
    [Fact]
    public void LargeMovementDrags()
    {
        input.PushMouseMove(Start);
        input.PushMouseDown(SilkMouseButton.Left);
        Frame();
        input.PushMouseMove(Far);

        Assert.Equal(new PointerDrag(Start, Far), Frame().Drag);

        input.PushMouseUp(SilkMouseButton.Left);
        Assert.All(Drain(), static f => Assert.Null(f.Tap));
    }

    /// <summary>A movement delivered together with the release is a drag, not a tap.</summary>
    [Fact]
    public void MovementArrivingWithTheReleaseIsNoTap()
    {
        input.PushTouchDown(1, Start);
        Frame();
        input.PushTouchMove(1, Far);
        input.PushTouchUp(1);

        var frame = Frame();

        Assert.Null(frame.Tap);
        Assert.Equal(new PointerDrag(Start, Far), frame.Drag);
    }

    /// <summary>A pinch zooms about its centre, never taps, and the remaining finger drags on without a jump.</summary>
    [Fact]
    public void PinchThenDragDoesNotJump()
    {
        input.PushTouchDown(1, Start);
        Frame();
        input.PushTouchDown(2, Far);
        Assert.Equal(default, Frame());
        input.PushTouchMove(2, new Vector2(300, 100));

        var pinch = Frame();

        Assert.Equal(new PointerPinch(new Vector2(200, 100), 2f), pinch.Pinch);
        Assert.Equal(new PointerDrag(new Vector2(150, 100), new Vector2(200, 100)), pinch.Drag);

        input.PushTouchUp(1);
        Assert.Equal(new PointerDrag(new Vector2(300, 100), new Vector2(300, 100)), Frame().Drag);
        input.PushTouchMove(2, new Vector2(310, 100));
        Assert.Equal(new PointerDrag(new Vector2(300, 100), new Vector2(310, 100)), Frame().Drag);
        input.PushTouchUp(2);
        Assert.All(Drain(), static f => Assert.Null(f.Tap));
    }

    /// <summary>A cancelled touch ends the gesture silently, and the next one works.</summary>
    [Fact]
    public void CancelDropsTheGesture()
    {
        input.PushTouchDown(1, Start);
        Frame();
        input.PushTouchCancel(1);
        Assert.All(Drain(), static f => Assert.Equal(default, f));

        input.PushTouchDown(1, Start);
        input.PushTouchUp(1);
        Assert.Contains(Drain(), static f => f.Tap is not null);
    }

    /// <summary>A gesture that begins over the interface stays ignored until every finger lifts.</summary>
    [Fact]
    public void GesturesBeginningOverTheInterfaceAreIgnored()
    {
        var ui = new UiPointerService { HitTest = static point => point.X < 150 };
        input.PushTouchDown(1, Start);
        Frame(ui);
        input.PushTouchDown(2, Far);
        Frame(ui);
        input.PushTouchUp(1);
        input.PushTouchMove(2, new Vector2(400, 100));
        Assert.Equal(default, Frame(ui));
        input.PushTouchUp(2);
        Assert.All(Drain(), static f => Assert.Equal(default, f));

        input.PushTouchDown(3, Far);
        input.PushTouchUp(3);
        Assert.Contains(Drain(), static f => f.Tap is not null);
    }
}

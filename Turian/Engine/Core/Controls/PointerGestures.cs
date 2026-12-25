namespace Turian.Engine.Core;

/// <summary>The movement of a drag, or of a pinch's centre, during one frame, in screen pixels.</summary>
/// <param name="From">Where it was.</param>
/// <param name="To">Where it is now.</param>
public readonly record struct PointerDrag(Vector2 From, Vector2 To);

/// <summary>The zoom of a two-finger pinch during one frame.</summary>
/// <param name="Centre">The point between the fingers, in screen pixels.</param>
/// <param name="Zoom">The finger distance relative to the previous frame; above 1 when they spread.</param>
public readonly record struct PointerPinch(Vector2 Centre, float Zoom);

/// <summary>The gestures recognised in one frame; each is <c>null</c> when it did not happen.</summary>
/// <param name="Tap">Where a press was released without moving, in screen pixels.</param>
/// <param name="Drag">The movement of the finger or mouse, or of a pinch's centre.</param>
/// <param name="Pinch">The zoom, while two fingers are down.</param>
public readonly record struct PointerGestureFrame(Vector2? Tap, PointerDrag? Drag, PointerPinch? Pinch);

/// <summary>
/// Tells taps, drags and pinches apart from touches or the left mouse button. A component owns one and advances it
/// once per frame; a gesture that begins over the interface is ignored until every pointer lifts.
/// </summary>
public sealed class PointerGestures
{
    const int mouseId = -1;

    int count;
    (int First, int Second) ids;
    bool accepted;
    bool moved;
    Vector2 start;
    Vector2 last;
    Vector2 current;
    float span;

    /// <summary>How far in screen pixels a press may move and still be a tap.</summary>
    public float TapTolerance { get; set; } = 16f;

    /// <summary>Reads this frame's pointers and reports what they did.</summary>
    /// <param name="input">The input to read.</param>
    /// <param name="ui">Says which points the interface covers; <c>null</c> ignores the interface.</param>
    public PointerGestureFrame Update(IInputSource input, UiPointerService? ui = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var touches = input.Touches;
        var down = 0;
        TouchPoint first = default, second = default;
        Vector2? released = null;
        var canceled = false;
        foreach (var touch in touches)
        {
            if (touch.Phase == TouchPhase.Canceled)
            {
                canceled = true;
            }
            else if (touch.Phase == TouchPhase.Ended)
            {
                if (touch.Id == ids.First) { released = touch.Position; }
            }
            else
            {
                if (down == 0) { first = touch; }
                else if (down == 1) { second = touch; }

                down++;
            }
        }

        // The first finger also drives the mouse, so the mouse counts only while no finger is reported.
        if (touches.Count == 0)
        {
            if (input.IsMouseButtonDown(MouseButton.Left) || input.WasMouseButtonPressed(MouseButton.Left))
            {
                first = first with { Id = mouseId, Position = input.MousePosition };
                down = 1;
            }
            else if (ids.First == mouseId && input.WasMouseButtonReleased(MouseButton.Left))
            {
                released = input.MousePosition;
            }
        }

        accepted &= !canceled;
        if (down == 0)
        {
            return Release(released);
        }

        if (count == 0)
        {
            accepted = !canceled && !(ui?.IsOverUi(first.Position) ?? false);
            moved = false;
            start = last = first.Position;
            ids = (first.Id, second.Id);
        }

        var step = down > 1 ? Pinch(first, second) : Drag(first);
        count = down;
        return accepted ? step : default;
    }

    PointerGestureFrame Release(Vector2? released)
    {
        PointerGestureFrame step = default;
        if (count == 1 && accepted)
        {
            // The last movement can arrive in the same frame as the release.
            if (released is { } end) { step = Drag(new TouchPoint { Id = ids.First, Position = end }); }

            if (!moved) { step = new(current, null, null); }
        }

        count = 0;
        return step;
    }

    PointerGestureFrame Drag(TouchPoint pointer)
    {
        current = pointer.Position;
        // A finger left over from a pinch, or replacing another, continues from where it is without a jump.
        if (count > 1 || pointer.Id != ids.First)
        {
            last = current;
            moved = true;
        }

        ids = (pointer.Id, 0);
        moved = moved || Vector2.Distance(start, current) > TapTolerance;
        if (!moved) { return default; }

        var drag = new PointerDrag(last, current);
        last = current;
        return new(null, drag, null);
    }

    PointerGestureFrame Pinch(TouchPoint first, TouchPoint second)
    {
        var centre = (first.Position + second.Position) / 2f;
        var distance = Math.Max(1f, Vector2.Distance(first.Position, second.Position));
        var step = count > 1 && ids == (first.Id, second.Id)
            ? new PointerGestureFrame(null, new(last, centre), new(centre, distance / span))
            : default;
        ids = (first.Id, second.Id);
        (moved, last, current, span) = (true, centre, centre, distance);
        return step;
    }
}

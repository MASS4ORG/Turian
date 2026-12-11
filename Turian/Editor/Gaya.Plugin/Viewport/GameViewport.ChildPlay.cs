namespace Gaya.Plugin.Turian;

/// <summary>The child-process Play half of <see cref="GameViewport"/>: shows the frames a Play worker sends and sizes it to the panel.</summary>
sealed partial class GameViewport
{
    long lastChildFrameReceived;
    Guid? childSession;
    bool childInputEnabled;
    (uint Width, uint Height)? childSize;
    Vector2? lastChildMouse;

    // Pointer moves closer than this (squared, in child pixels) to the last sent one are not worth a message.
    const float ChildMouseMoveThreshold = 1e-4f;

    void RenderChildFrame(Gui gui)
    {
        if (processPlay is not { } session)
        {
            return;
        }
        if (session.TakeLatestFrame() is { } latest)
        {
            frame?.Dispose();
            frame = Snapshot(latest.Pixels, latest.Width, latest.Height);
            lastChildFrameReceived = latest.ReceivedTimestamp;
            session.InputLatency.Drawn(latest.AppliedInputSequence);
        }

        var rect = gui.CurrentNode.Rect;
        if (frame is not null)
        {
            gui.DrawImage(frame, rect);
        }

        var age = Stopwatch.GetElapsedTime(lastChildFrameReceived);
        if (session.State == PlayState.Paused)
        {
            gui.DrawText(text.T("Paused"), ThemeTokens.Current.Text(12), ThemeTokens.Current.InkDim,
                centerInRect: false);
        }
        else if (lastChildFrameReceived == 0)
        {
            // No frame of this session yet: a stall cannot be told apart from the start-up wait.
            gui.DrawText(text.T("Starting Play…"), ThemeTokens.Current.Text(12), ThemeTokens.Current.InkDim,
                centerInRect: false);
        }
        else if (age >= TimeSpan.FromMilliseconds(500))
        {
            gui.DrawText(text.T("Play worker stalled — input released."), ThemeTokens.Current.Text(12),
                ThemeTokens.Current.Error, centerInRect: false);
        }
        else if (age > TimeSpan.FromMilliseconds(100))
        {
            gui.DrawText(text.T("Play frame is stale."), ThemeTokens.Current.Text(12), ThemeTokens.Current.Warning,
                centerInRect: false);
        }
    }

    /// <summary>Asks the child to render at the panel's pixel size whenever that size changes during a session.</summary>
    void SyncChildSize(StudioPlayProcessSession session, Rect rect)
    {
        var size = PixelSize(rect);
        if (!session.IsReady || childSize == size)
        {
            return;
        }

        childSize = size;
        _ = session.ResizeAsync(size.Width, size.Height);
    }

    /// <summary>The panel's size in whole pixels, the size the in-process renderer and the child both draw at.</summary>
    static (uint Width, uint Height) PixelSize(Rect rect) =>
        ((uint)Math.Max(1f, rect.W), (uint)Math.Max(1f, rect.H));

    void DiffProcessButtons(IInputHandler input, bool active, IPlayInputSink sink)
    {
        foreach (var button in GuinevereInputMap.Buttons)
        {
            var down = active && input.IsMouseButtonDown(button);
            if (down == heldButtons.Contains(button)
                || GuinevereInputMap.ToSilkMouseButton(button) is not { } mapped)
            {
                continue;
            }
            if (down)
            {
                heldButtons.Add(button);
                sink.MouseDown(mapped);
            }
            else
            {
                heldButtons.Remove(button);
                sink.MouseUp(mapped);
            }
        }
    }
}

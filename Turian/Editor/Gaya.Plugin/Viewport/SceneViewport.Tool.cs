namespace Gaya.Plugin.Turian;

/// <summary>The Scene viewport's side of the tools editor bricks contribute.</summary>
sealed partial class SceneViewport
{
    // The gesture stays consumed until its release, even after the tool that captured it is gone.
    bool toolOwnsDrag;
    IViewportTool? capturedTool;
    Node? capturedRoot;

    IViewportTool? ActiveTool => playMode.IsActive ? null : tools?.ActiveTool;

    /// <summary>Offers this frame's pointer to the active tool.</summary>
    /// <returns>True when a tool owns the gesture, so the gizmo, marquee, camera and pick leave it alone.</returns>
    bool DispatchTool(IInputHandler input, ViewportGesturePhase phase, Vector2 local, bool hovered)
    {
        if (capturedTool is { } captured && (playMode.IsActive || input.IsKeyPressed(KeyboardKey.Escape)
            || !ReferenceEquals(sceneTree.CurrentSceneRoot, capturedRoot) || !tools!.IsUsable(captured)))
        {
            CancelToolGesture();
        }

        if (toolOwnsDrag && phase != ViewportGesturePhase.Pressed)
        {
            if (capturedTool is { } owner)
            {
                var step = phase == ViewportGesturePhase.Dragged
                    ? ViewportToolPhase.Dragged : ViewportToolPhase.Released;
                if (SendToTool(owner, Pointer(step, capturedRoot!)) is null || step == ViewportToolPhase.Released)
                {
                    capturedTool = null;
                }
            }

            toolOwnsDrag = phase == ViewportGesturePhase.Dragged;
            return true;
        }

        toolOwnsDrag = false;
        if (ActiveTool is not { } tool || sceneTree.CurrentSceneRoot is not { } root)
        {
            return false;
        }

        if (phase != ViewportGesturePhase.Pressed)
        {
            SendToTool(tool, Pointer(ViewportToolPhase.Hover, root));
            return false;
        }

        if (!controller!.IsLeftButton || controller.IsAlt || controller.IsMiddleButton || controller.IsRightButton
            || SendToTool(tool, Pointer(ViewportToolPhase.Pressed, root)) != true)
        {
            return false;
        }

        toolOwnsDrag = true;
        capturedTool = tool;
        capturedRoot = root;
        gizmoOwnsDrag = false;
        marqueeOwnsDrag = false;
        return true;

        ViewportToolPointer Pointer(ViewportToolPhase step, Node node)
        {
            var inside = hovered || phase is ViewportGesturePhase.Dragged or ViewportGesturePhase.Released;
            inside &= local.X >= 0 && local.Y >= 0 && local.X < ViewportSize.X && local.Y < ViewportSize.Y;
            return new ViewportToolPointer(step,
                inside ? CameraMath.ScreenPointToRay(service!.Camera, local, ViewportSize) : null, node,
                input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift),
                input.IsKeyDown(KeyboardKey.LeftControl) || input.IsKeyDown(KeyboardKey.RightControl));
        }
    }

    void CancelToolGesture()
    {
        if (capturedTool is not { } tool)
        {
            return;
        }

        capturedTool = null;
        SendToTool(tool, new ViewportToolPointer(ViewportToolPhase.Cancelled, null, capturedRoot!));
    }

    /// <returns>The tool's answer, or null when it threw.</returns>
    bool? SendToTool(IViewportTool tool, in ViewportToolPointer pointer)
    {
        try
        {
            return tool.OnPointer(pointer);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "A viewport tool {Tool} failed", tool.GetType().Name);
            return null;
        }
    }

    void DrawTool(IViewportTool tool, Gizmos g)
    {
        try
        {
            tool.Draw(g);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "A viewport tool {Tool} failed to draw", tool.GetType().Name);
        }
    }
}

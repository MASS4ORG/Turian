namespace Gaya.Plugin.Turian;

/// <summary>Pointer navigation of a scene preview: orbit, zoom, pan and reset.</summary>
sealed partial class AssetPreviewView
{
    readonly PreviewOrbit orbit = new();
    bool hovered;

    void Navigate(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            // Listening at the root: overlay slots span the window and are the wheel's target, not the preview.
            // Preventing the event keeps the inspector from scrolling.
            gui.RootNode!.On<ScrollEvent>(e =>
            {
                if (!hovered)
                {
                    return;
                }

                orbit.ZoomBy(e.Delta);
                e.PreventDefault();
                gui.RequestFrame();
            });
            return;
        }

        var interactable = gui.GetInteractable();
        hovered = interactable.OnHover();
        if (interactable.OnClick(out var clicks) && clicks == 2)
        {
            orbit.Reset();
            gui.RequestFrame();
        }

        // One button per frame: asking about a button that is up ends the drag the other one holds.
        var button = gui.Input.IsMouseButtonDown(MouseButton.Middle) ? MouseButton.Middle : MouseButton.Left;
        if (!interactable.OnDrag(out var drag, button) || drag.FrameDelta == Vector2.Zero)
        {
            return;
        }

        if (button == MouseButton.Middle || gui.Input.IsKeyDown(KeyboardKey.LeftShift)
                                         || gui.Input.IsKeyDown(KeyboardKey.RightShift))
        {
            Pan(gui, drag.FrameDelta);
        }
        else
        {
            orbit.Orbit(drag.FrameDelta);
            gui.RequestFrame();
        }
    }

    void Pan(Gui gui, Vector2 delta)
    {
        orbit.Pan(delta, service!.Camera, gui.CurrentNode.Rect.H);
        gui.RequestFrame();
    }
}

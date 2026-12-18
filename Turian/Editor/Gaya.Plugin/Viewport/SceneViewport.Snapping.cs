namespace Gaya.Plugin.Turian;

/// <summary>The Scene view's snapping switches: the toggles, the keys held to flip them, and Snap to Floor.</summary>
sealed partial class SceneViewport
{
    const string transformPage = "gaya.turian.sceneTransform";

    FloorSnap? floorSnap;
    bool ctrlHeld;
    bool shiftHeld;
    bool vertexKeyHeld;

    /// <summary>Whether transform gestures and drops snap right now: the setting, inverted while Ctrl is held.</summary>
    bool SnapActive => cameraSettings.Tools.SnapEnabled != ctrlHeld;

    /// <summary>Turns grid and interval snapping on or off.</summary>
    public void ToggleSnapping()
    {
        cameraSettings.Tools.SnapEnabled = !cameraSettings.Tools.SnapEnabled;
        cameraSettings.NotifyChanged(transformPage);
    }

    /// <summary>Turns surface snapping on or off.</summary>
    public void ToggleSurfaceSnapping()
    {
        cameraSettings.Tools.SurfaceSnap = !cameraSettings.Tools.SurfaceSnap;
        cameraSettings.NotifyChanged(transformPage);
    }

    /// <summary>Drops the selection straight down onto the first surface below it, or the ground plane, as one undo step.</summary>
    public void SnapToFloor()
    {
        if (playMode.IsActive || inspector.SelectedNodes.Count == 0 || sceneTree.CurrentSceneRoot is not { } root)
        {
            return;
        }

        floorSnap ??= new FloorSnap(surfaces);
        var notify = inspector.CreateMutationNotifier();
        undo.BeginGesture();
        try
        {
            foreach (var moved in floorSnap.Apply(root, inspector.SelectedNodes, cameraSettings.View,
                         node => undo.RecordObject(node, "Snap to Floor")))
            {
                notify(moved);
            }
        }
        finally
        {
            undo.EndGesture();
        }
    }

    /// <summary>Reads the held keys that change snapping, so the whole frame agrees on them.</summary>
    void ReadSnapKeys(Gui gui)
    {
        var input = gui.Input;
        ctrlHeld = input.IsKeyDown(KeyboardKey.LeftControl) || input.IsKeyDown(KeyboardKey.RightControl);
        shiftHeld = input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift);
        var typing = gui.Focus.IsTextInputFocused;
        vertexKeyHeld = cameraSettings.Navigation is { } navigation
            ? navigation.IsVertexSnapHeld(input, typing)
            : !typing && input.IsKeyDown(KeyboardKey.V);
    }
}

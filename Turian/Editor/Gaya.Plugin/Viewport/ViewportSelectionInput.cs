namespace Gaya.Plugin.Turian;

/// <summary>How the Scene and Game views read a selection click, so both treat modifiers and drags alike.</summary>
static class ViewportSelectionInput
{
    /// <summary>Pointer travel, in pixels, under which a press-release still counts as a click.</summary>
    public const float ClickDragThreshold = 4f;

    /// <summary>Whether Shift adds to the selection and Ctrl or Super toggles it.</summary>
    /// <param name="input">The current input state.</param>
    public static (bool Additive, bool Toggle) Modifiers(IInputHandler input) => (
        input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift),
        input.IsKeyDown(KeyboardKey.LeftControl) || input.IsKeyDown(KeyboardKey.RightControl)
        || input.IsKeyDown(KeyboardKey.LeftSuper) || input.IsKeyDown(KeyboardKey.RightSuper));

    /// <summary>Whether the pointer stayed close enough to where it was pressed for the release to be a click.</summary>
    /// <param name="press">Where the button went down.</param>
    /// <param name="release">Where it came up.</param>
    public static bool IsClick(Vector2 press, Vector2 release) =>
        Math.Abs(release.X - press.X) <= ClickDragThreshold && Math.Abs(release.Y - press.Y) <= ClickDragThreshold;
}

namespace Turian.Editor.Core;

/// <summary>Which editor viewport a selection click happened in.</summary>
public enum ViewportPickSource
{
    /// <summary>The Scene viewport, drawn through the editor camera.</summary>
    Scene,

    /// <summary>The Game viewport, drawn through the scene's own camera.</summary>
    Game,
}

/// <summary>A selection click in an editor viewport, offered to pickers before the host selects a scene object.</summary>
/// <param name="Root">The root drawn in that viewport.</param>
/// <param name="Position">The click position in pixels, relative to the viewport's top-left corner.</param>
/// <param name="ViewportSize">The size in pixels of what the viewport drew.</param>
/// <param name="Source">The viewport the click happened in.</param>
/// <param name="Additive">Whether the click extends the selection.</param>
/// <param name="Toggle">Whether the click flips the picked object in the selection.</param>
/// <param name="Presenter">The overlay presenter that drew into that viewport this frame, or null when there is none.</param>
public readonly record struct ViewportPick(
    Node Root,
    Vector2 Position,
    Vector2 ViewportSize,
    ViewportPickSource Source,
    bool Additive,
    bool Toggle,
    object? Presenter)
{
    /// <summary>Optional policy for selecting the scene node that owns a hit.</summary>
    public Func<Node, bool>? CanSelectNode { get; init; }
}

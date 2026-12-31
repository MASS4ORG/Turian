namespace Turian.Editor.Core;

/// <summary>What the pointer did to a viewport tool during one frame.</summary>
public enum ViewportToolPhase
{
    /// <summary>No gesture belongs to the tool.</summary>
    Hover,

    /// <summary>The left button went down.</summary>
    Pressed,

    /// <summary>The left button is still held on a gesture the tool captured.</summary>
    Dragged,

    /// <summary>The captured gesture ended with the button going up.</summary>
    Released,

    /// <summary>The captured gesture ended early, so the tool discards or finishes what it started.</summary>
    Cancelled,
}

/// <summary>One pointer event offered to a viewport tool.</summary>
/// <param name="Phase">What the pointer did.</param>
/// <param name="Ray">The world-space ray under the pointer; null when the pointer is outside the viewport.</param>
/// <param name="Root">The root node of the edited scene.</param>
/// <param name="Shift">Whether a Shift key is held.</param>
/// <param name="Control">Whether a Ctrl key is held.</param>
public readonly record struct ViewportToolPointer(
    ViewportToolPhase Phase, Ray? Ray, Node Root, bool Shift = false, bool Control = false);

/// <summary>
/// Lets an editor brick own a left-button drag in the Scene viewport and draw over it. While a tool is active the
/// transform gizmo is hidden.
/// </summary>
public interface IViewportTool
{
    /// <summary>Whether the tool takes pointer input and draws.</summary>
    bool IsActive { get; }

    /// <summary>Runs as part of each frame the Scene view renders, whether or not the tool is active.</summary>
    void Update()
    {
    }

    /// <summary>Handles one pointer event.</summary>
    /// <param name="pointer">The event.</param>
    /// <returns>True on a press to capture the gesture until it ends; ignored for other phases.</returns>
    bool OnPointer(ViewportToolPointer pointer);

    /// <summary>Draws the tool's overlay, even while scene gizmos are turned off.</summary>
    /// <param name="gizmos">The viewport's gizmo buffer for this frame.</param>
    void Draw(Gizmos gizmos);
}

namespace Turian.Editor.Core;

/// <summary>Lets an editor brick select something it drew in a viewport, before the host picks a scene object.</summary>
public interface IViewportPicker
{
    /// <summary>Handles a selection click that landed on something this picker owns.</summary>
    /// <param name="pick">The click.</param>
    /// <returns>True when the click was handled, so the host skips its own pick.</returns>
    bool TryPick(ViewportPick pick);
}

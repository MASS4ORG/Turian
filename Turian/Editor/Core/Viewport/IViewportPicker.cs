namespace Turian.Editor.Core;

/// <summary>Lets an editor brick select something it drew in a viewport, before the host picks a scene object.</summary>
public interface IViewportPicker
{
    /// <summary>Handles a selection click that landed on something this picker owns.</summary>
    /// <param name="pick">The click.</param>
    /// <returns>True when the click was handled, so the host skips its own pick.</returns>
    bool TryPick(ViewportPick pick);

    /// <summary>
    /// Finds where a ray meets scene geometry this picker knows and the host does not, so the click goes to whatever is
    /// nearest.
    /// </summary>
    /// <param name="root">Root of the hierarchy drawn in the Scene view.</param>
    /// <param name="ray">The world-space ray with a normalized direction.</param>
    /// <returns>The nodes hit, each with its distance along the ray.</returns>
    IEnumerable<(Node Node, float Distance)> Raycast(Node root, Ray ray) => [];

    /// <summary>The world bounds of geometry this picker knows for a node, used to frame it.</summary>
    /// <param name="node">The node to measure.</param>
    /// <returns>The bounds, or <see cref="Bounds.Empty"/> when the node has none of that geometry.</returns>
    Bounds BoundsOf(Node node) => Bounds.Empty;
}

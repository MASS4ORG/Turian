namespace Turian.Engine.Core;

/// <summary>
/// Tells gameplay whether the interface covers a screen point, so a tap on a button does not also act on the world.
/// The interface package supplies the test; without one nothing is covered.
/// </summary>
public sealed class UiPointerService
{
    /// <summary>The interface package's test over its last drawn frame, taking screen pixels from the top-left.</summary>
    public Func<Vector2, bool>? HitTest { get; set; }

    /// <summary>Whether the interface drew something at a point in its last frame.</summary>
    /// <param name="screenPixels">The point in the pixels <see cref="IInputSource"/> reports.</param>
    public bool IsOverUi(Vector2 screenPixels) => HitTest?.Invoke(screenPixels) ?? false;
}

namespace Turian.Engine.Core;

/// <summary>
/// Supplies keyboard and mouse state to gameplay code, decoupled from where the events come from.
///
/// <para>
/// Standalone players and the Studio Game panel supply the input. Inject it into components that need raw input.
/// Hosts without input may leave optional references unbound.
/// </para>
/// </summary>
/// <remarks>
/// Implementations are driven from the game-loop thread. <see cref="NewFrame"/> is called once per
/// tick, after all update callbacks have run: by <see cref="SceneTicker"/>, or by a host that draws the
/// interface after the tick (<see cref="SceneTicker.EndsInputFrame"/>).
/// </remarks>
public interface IInputSource
{
    /// <summary>Gets the text entered during the current frame, cleared by <see cref="NewFrame"/>.</summary>
    string TypedText => string.Empty;

    /// <summary>Gets the input frame generation. Sources that provide text advance it in <see cref="NewFrame"/>.</summary>
    ulong InputFrame => 0;

    /// <summary>Reads text from the platform clipboard, or an empty string when unavailable.</summary>
    string GetClipboardText() => string.Empty;

    /// <summary>Writes text to the platform clipboard when available.</summary>
    void SetClipboardText(string text) { }

    /// <summary>Reports whether a text control currently accepts input.</summary>
    void SetTextInputActive(bool active) { }

    /// <summary>Returns <c>true</c> while <paramref name="key"/> is held down.</summary>
    bool IsKeyDown(Key key);

    /// <summary>Returns <c>true</c> only during the frame in which <paramref name="key"/> went down.</summary>
    bool WasKeyPressed(Key key);

    /// <summary>Returns <c>true</c> only during the frame in which <paramref name="key"/> went up.</summary>
    bool WasKeyReleased(Key key);

    /// <summary>Returns <c>true</c> while <paramref name="button"/> is held down.</summary>
    bool IsMouseButtonDown(MouseButton button);

    /// <summary>Returns <c>true</c> only during the frame in which <paramref name="button"/> went down.</summary>
    bool WasMouseButtonPressed(MouseButton button);

    /// <summary>Returns <c>true</c> only during the frame in which <paramref name="button"/> went up.</summary>
    bool WasMouseButtonReleased(MouseButton button);

    /// <summary>Gets the pointer position in viewport pixels, with the origin at the top-left.</summary>
    Vector2 MousePosition { get; }

    /// <summary>Gets the pointer movement, in pixels, accumulated during the current frame.</summary>
    Vector2 MouseDelta { get; }

    /// <summary>Gets the scroll-wheel movement, in notches, accumulated during the current frame.</summary>
    float MouseScrollDelta { get; }

    /// <summary>
    /// Ends the current frame: clears the per-frame edges reported by <see cref="WasKeyPressed"/>,
    /// <see cref="WasKeyReleased"/> and their mouse counterparts, and clears deltas and typed text.
    /// </summary>
    void NewFrame();

    /// <summary>The fingers on the screen this frame, oldest contact first. Sources without touch report none.</summary>
    IReadOnlyList<TouchPoint> Touches => [];

    /// <summary>
    /// Player slots with a gamepad attached. A source with no gamepad support reports none, which is
    /// what the Studio's play mode does today.
    /// </summary>
    IReadOnlyList<int> ConnectedGamepads => [];

    /// <summary>Returns <c>true</c> while a gamepad button is held.</summary>
    /// <param name="button">The button to test.</param>
    /// <param name="playerIndex">The player slot, or −1 for any attached gamepad.</param>
    bool IsGamepadButtonDown(GamepadButton button, int playerIndex = -1) => false;

    /// <summary>Returns <c>true</c> only during the frame in which a gamepad button went down.</summary>
    /// <param name="button">The button to test.</param>
    /// <param name="playerIndex">The player slot, or −1 for any attached gamepad.</param>
    bool WasGamepadButtonPressed(GamepadButton button, int playerIndex = -1) => false;

    /// <summary>Returns <c>true</c> only during the frame in which a gamepad button went up.</summary>
    /// <param name="button">The button to test.</param>
    /// <param name="playerIndex">The player slot, or −1 for any attached gamepad.</param>
    bool WasGamepadButtonReleased(GamepadButton button, int playerIndex = -1) => false;

    /// <summary>
    /// Reads a gamepad axis: −1 to 1 for a stick, 0 to 1 for a trigger, already past its dead zone.
    /// </summary>
    /// <param name="axis">The axis to read.</param>
    /// <param name="playerIndex">The player slot, or −1 for the attached gamepad furthest from rest.</param>
    float GetGamepadAxis(GamepadAxis axis, int playerIndex = -1) => 0f;
}

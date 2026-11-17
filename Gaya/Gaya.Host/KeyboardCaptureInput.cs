using System.Numerics;

namespace Gaya.Host;

/// <summary>Masks keyboard polling and events while preserving pointer and clipboard input for Studio.</summary>
sealed class KeyboardCaptureInput : IKeyboardCapture, IInputHandler
{
    readonly Gui gui;
    ulong? releasedFrame;

    /// <summary>Places a keyboard filter between Guinevere and its platform input handler.</summary>
    public KeyboardCaptureInput(Gui gui)
    {
        this.gui = gui;
        var source = gui.PlatformInput;
        Input = source is KeyboardCaptureInput previous ? previous.Input : source;
        gui.Input = this;
    }

    /// <inheritdoc />
    public IInputHandler Input { get; }

    /// <inheritdoc />
    public bool IsActive => releasedFrame is null;

    /// <summary>Keeps the release keystroke out of Studio for the rest of its frame.</summary>
    public bool BlocksKeyboard => IsActive || releasedFrame == gui.Time.Frames;

    /// <inheritdoc />
    public void Dispose() => releasedFrame ??= gui.Time.Frames;

    /// <inheritdoc />
    public bool IsAnyKeyDown => !BlocksKeyboard && Input.IsAnyKeyDown;
    /// <inheritdoc />
    public bool IsKeyPressed(KeyboardKey key) => !BlocksKeyboard && Input.IsKeyPressed(key);
    /// <inheritdoc />
    public bool IsKeyDown(KeyboardKey key) => !BlocksKeyboard && Input.IsKeyDown(key);
    /// <inheritdoc />
    public bool IsKeyUp(KeyboardKey key) => !BlocksKeyboard && Input.IsKeyUp(key);
    /// <inheritdoc />
    public string GetTypedCharacters()
    {
        var text = Input.GetTypedCharacters();
        return BlocksKeyboard ? string.Empty : text;
    }

    /// <inheritdoc />
    public Vector2 MouseDelta => Input.MouseDelta;
    /// <inheritdoc />
    public Vector2 MousePosition => Input.MousePosition;
    /// <inheritdoc />
    public float MouseWheelDelta => Input.MouseWheelDelta;
    /// <inheritdoc />
    public Vector2 PrevMousePosition => Input.PrevMousePosition;
    /// <inheritdoc />
    public bool IsMouseButtonPressed(MouseButton button) => Input.IsMouseButtonPressed(button);
    /// <inheritdoc />
    public bool IsMouseButtonDown(MouseButton button) => Input.IsMouseButtonDown(button);
    /// <inheritdoc />
    public bool IsMouseButtonUp(MouseButton button) => Input.IsMouseButtonUp(button);
    /// <inheritdoc />
    public string GetClipboardText() => Input.GetClipboardText();
    /// <inheritdoc />
    public void SetClipboardText(string text) => Input.SetClipboardText(text);
}

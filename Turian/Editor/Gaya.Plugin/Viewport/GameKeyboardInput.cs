namespace Gaya.Plugin.Turian;

/// <summary>Owns the Game viewport's keyboard route for as long as it is playing and focused.</summary>
sealed class GameKeyboardInput(IShortcutService shortcuts)
{
    static readonly KeyboardKey[] OtherModifiers =
        [KeyboardKey.LeftControl, KeyboardKey.RightControl, KeyboardKey.LeftAlt, KeyboardKey.RightAlt,
            KeyboardKey.LeftSuper, KeyboardKey.RightSuper];
    static readonly KeyboardKey[] ClipboardModifiers =
        [KeyboardKey.LeftControl, KeyboardKey.RightControl, KeyboardKey.LeftSuper, KeyboardKey.RightSuper];
    static readonly IReadOnlyList<(KeyboardKey Source, SilkKey Target)> PasteKeyOrder =
        [.. GuinevereInputMap.Keys.OrderBy(static key => ClipboardModifiers.Contains(key.Source) ? 0 : 1)];

    readonly HashSet<SilkKey> held = [];
    readonly HashSet<KeyboardKey> heldOnStart = [];
    IKeyboardCapture? capture;
    bool visible;
    bool focusRequested;
    bool wasPlaying;

    /// <summary>Whether the Game view currently owns keyboard input.</summary>
    public bool IsCaptured => capture?.IsActive == true;

    /// <summary>Acquires, releases, or forwards keyboard input within the playing viewport.</summary>
    public void Render(Gui gui, BufferedInputSource game)
    {
        game.ReadClipboard = gui.Input.GetClipboardText;
        game.WriteClipboard = gui.Input.SetClipboardText;
        Render(gui, new BufferedPlayInputSink(game));
    }

    /// <summary>Acquires, releases, or forwards keyboard input to the active play transport.</summary>
    public void Render(Gui gui, IPlayInputSink game)
    {
        visible = true;
        gui.RegisterFocusable(claimsArrowKeys: IsCaptured);
        if (capture is { IsActive: true } current)
        {
            ForwardCapturedInput(gui, game, current.Input);
            return;
        }

        if (capture is not null)
        {
            Release(game);
        }

        if (focusRequested || gui.GetInteractable().OnClick())
        {
            Acquire(gui);
        }
    }

    void Acquire(Gui gui)
    {
        var automatic = focusRequested;
        focusRequested = false;
        capture = shortcuts.CaptureKeyboard(gui);
        if (automatic)
        {
            heldOnStart.UnionWith(GuinevereInputMap.Keys.Select(static key => key.Source)
                .Where(capture.Input.IsKeyDown));
        }

        gui.RequestFocus(automatic ? FocusReason.Programmatic : FocusReason.Mouse);
        gui.RequestFrame();
    }

    void ForwardCapturedInput(Gui gui, IPlayInputSink game, IInputHandler input)
    {
        if (ReleasePressed(input))
        {
            gui.ClearFocus();
            Release(game);
            return;
        }

        if (!gui.IsPointerIn(gui.CurrentNode.Rect) && PointerPressed(input))
        {
            Release(game);
            return;
        }

        var text = input.GetTypedCharacters();
        if (!string.IsNullOrEmpty(text))
        {
            game.TypeText(text);
        }

        var paste = input.IsKeyPressed(KeyboardKey.V) && ClipboardModifiers.Any(input.IsKeyDown)
            ? input.GetClipboardText()
            : null;

        var keys = paste is null ? GuinevereInputMap.Keys : PasteKeyOrder;
        foreach (var (source, target) in keys)
        {
            ForwardKey(game, input, source, target, paste);
        }
    }

    static bool PointerPressed(IInputHandler input) => input.IsMouseButtonPressed(MouseButton.Left)
        || input.IsMouseButtonPressed(MouseButton.Right) || input.IsMouseButtonPressed(MouseButton.Middle);

    static bool ReleasePressed(IInputHandler input) => input.IsKeyPressed(KeyboardKey.F1)
        && (input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift))
        && !OtherModifiers.Any(input.IsKeyDown);

    void ForwardKey(IPlayInputSink game, IInputHandler input, KeyboardKey source, SilkKey target,
        string? clipboardSnapshot = null)
    {
        var down = input.IsKeyDown(source);
        var ignored = down ? heldOnStart.Contains(source) : heldOnStart.Remove(source);
        if (ignored)
        {
            return;
        }

        if (down)
        {
            if (held.Add(target))
            {
                game.KeyDown(target, source == KeyboardKey.V ? clipboardSnapshot : null);
            }
        }
        else if (held.Remove(target))
        {
            game.KeyUp(target);
        }
        else if (input.IsKeyPressed(source))
        {
            game.KeyDown(target, source == KeyboardKey.V ? clipboardSnapshot : null);
            game.KeyUp(target);
        }
    }

    /// <summary>Releases the keyboard before simulation ticks when the viewport is hidden or play is suspended.</summary>
    public void EndFrame(BufferedInputSource game, bool playing, bool gamePanelFocused) =>
        EndFrame(new BufferedPlayInputSink(game), playing, gamePanelFocused);

    /// <summary>Releases captured keys if the child session or its viewport is no longer active.</summary>
    public void EndFrame(IPlayInputSink game, bool playing, bool gamePanelFocused)
    {
        var canCapture = playing && gamePanelFocused;
        if (!visible || !canCapture)
        {
            Release(game);
        }

        focusRequested = canCapture && (focusRequested || !wasPlaying);
        wasPlaying = playing;
        visible = false;
    }

    void Release(IPlayInputSink game)
    {
        capture?.Dispose();
        capture = null;
        foreach (var key in held)
        {
            game.KeyUp(key);
        }

        held.Clear();
        heldOnStart.Clear();
    }
}

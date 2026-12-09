namespace Gaya.Plugin.Turian;

/// <summary>Owns the Game viewport's keyboard route for as long as it is playing and focused.</summary>
sealed class GameKeyboardInput(IShortcutService shortcuts)
{
    static readonly KeyboardKey[] OtherModifiers =
        [KeyboardKey.LeftControl, KeyboardKey.RightControl, KeyboardKey.LeftAlt, KeyboardKey.RightAlt,
            KeyboardKey.LeftSuper, KeyboardKey.RightSuper];

    readonly HashSet<SilkKey> held = [];
    readonly HashSet<KeyboardKey> heldOnStart = [];
    IKeyboardCapture? capture;
    bool visible;
    bool focusRequested;
    bool wasPlaying;

    /// <summary>Acquires, releases, or forwards keyboard input within the playing viewport.</summary>
    public void Render(Gui gui, BufferedInputSource game) => Render(gui, new BufferedPlayInputSink(game));

    /// <summary>Acquires, releases, or forwards keyboard input to the active play transport.</summary>
    public void Render(Gui gui, IPlayInputSink game)
    {
        visible = true;
        gui.RegisterFocusable(claimsArrowKeys: capture?.IsActive == true);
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
        _ = input.GetTypedCharacters();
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

        foreach (var (source, target) in GuinevereInputMap.Keys)
        {
            ForwardKey(game, input, source, target);
        }
    }

    static bool PointerPressed(IInputHandler input) => input.IsMouseButtonPressed(MouseButton.Left)
        || input.IsMouseButtonPressed(MouseButton.Right) || input.IsMouseButtonPressed(MouseButton.Middle);

    static bool ReleasePressed(IInputHandler input) => input.IsKeyPressed(KeyboardKey.F1)
        && (input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift))
        && !OtherModifiers.Any(input.IsKeyDown);

    void ForwardKey(IPlayInputSink game, IInputHandler input, KeyboardKey source, SilkKey target)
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
                game.KeyDown(target);
            }
        }
        else if (held.Remove(target))
        {
            game.KeyUp(target);
        }
        else if (input.IsKeyPressed(source))
        {
            game.KeyDown(target);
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

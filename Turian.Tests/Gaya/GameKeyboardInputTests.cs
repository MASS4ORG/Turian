using SilkKey = Silk.NET.Input.Key;

namespace Turian.Tests;

/// <summary>Exercises exclusive Play keyboard input through the workbench's normal shortcut dispatch.</summary>
public sealed class GameKeyboardInputTests
{
    /// <summary>Play takes keyboard ownership and preserves gameplay arrows, modifiers, function keys and Escape.</summary>
    [Fact]
    public void PlayRoutesGameplayKeysAwayFromStudioShortcuts()
    {
        using var frame = new WorkbenchFrame();
        var game = new BufferedInputSource();
        var keyboard = OpenGame(frame, game);
        var studioInvocations = 0;
        frame.Commands.Register(new CommandDescriptor("test.undo", "Undo", _ => studioInvocations++));
        frame.Shortcuts.Add(new KeyBinding("test.undo", GKey.Z, KeyModifiers.Ctrl | KeyModifiers.Shift));

        frame.Input.IsKeyDown(GKey.F5).Returns(true);
        keyboard.EndFrame(game, playing: true, gamePanelFocused: true);
        Draw(frame, keyboard, game);

        frame.Input.IsKeyDown(GKey.LeftControl).Returns(true);
        frame.Input.IsKeyDown(GKey.LeftShift).Returns(true);
        frame.Input.IsKeyDown(GKey.RightSuper).Returns(true);
        frame.Input.IsKeyDown(GKey.Right).Returns(true);
        frame.Input.IsKeyDown(GKey.F2).Returns(true);
        frame.Input.IsKeyPressed(GKey.F1).Returns(true);
        frame.Input.IsKeyPressed(GKey.Z).Returns(true);
        frame.Input.IsKeyPressed(GKey.Escape).Returns(true);
        Draw(frame, keyboard, game);

        Assert.Equal(0, studioInvocations);
        Assert.False(game.IsKeyDown(Key.F5));
        Assert.False(frame.Gui.Input.IsKeyDown(GKey.Right));
        Assert.True(game.IsKeyDown(Key.Right));
        Assert.True(game.IsKeyDown(Key.ControlLeft));
        Assert.True(game.IsKeyDown(Key.ShiftLeft));
        Assert.True(game.IsKeyDown(Key.SuperRight));
        Assert.True(game.IsKeyDown(Key.F2));
        Assert.True(game.WasKeyPressed(Key.F1));
        Assert.True(game.WasKeyPressed(Key.Z));
        Assert.True(game.WasKeyPressed(Key.Escape));

        frame.Input.IsKeyDown(GKey.Right).Returns(false);
        frame.Input.IsKeyDown(GKey.F5).Returns(false);
        Draw(frame, keyboard, game);
        Assert.True(game.WasKeyReleased(Key.Right));
        Assert.False(game.WasKeyPressed(Key.F5));
    }

    /// <summary>Captured Unicode text reaches the running input source once and stops when capture ends.</summary>
    [Fact]
    public void PlayRoutesTypedTextWithoutReplayingOrLeakingIt()
    {
        using var frame = new WorkbenchFrame();
        var game = new BufferedInputSource();
        var keyboard = OpenGame(frame, game);
        keyboard.EndFrame(game, playing: true, gamePanelFocused: true);
        Draw(frame, keyboard, game);

        frame.Input.GetTypedCharacters().Returns("café🙂");
        Draw(frame, keyboard, game);
        Assert.Equal("café🙂", game.TypedText);

        game.NewFrame();
        frame.Input.GetTypedCharacters().Returns(string.Empty);
        Draw(frame, keyboard, game);
        Assert.Empty(game.TypedText);

        frame.Input.GetTypedCharacters().Returns("blocked");
        keyboard.EndFrame(game, playing: true, gamePanelFocused: false);
        Draw(frame, keyboard, game);
        Assert.Empty(game.TypedText);

        keyboard.EndFrame(game, playing: true, gamePanelFocused: true);
        Draw(frame, keyboard, game);
        game.NewFrame();
        frame.Input.IsKeyDown(GKey.LeftShift).Returns(true);
        frame.Input.IsKeyPressed(GKey.F1).Returns(true);
        frame.Input.GetTypedCharacters().Returns("release-frame");
        Draw(frame, keyboard, game);
        Assert.Empty(game.TypedText);
    }

    /// <summary>A captured paste snapshots the host clipboard before forwarding the shortcut to child play.</summary>
    [Fact]
    public void PlaySnapshotsClipboardOnlyForCapturedPaste()
    {
        using var frame = new WorkbenchFrame();
        var sink = new RecordingInputSink();
        var keyboard = OpenGame(frame, sink);
        keyboard.EndFrame(sink, playing: true, gamePanelFocused: true);
        Draw(frame, keyboard, sink);

        frame.Input.GetClipboardText().Returns("paste🙂");
        frame.Input.GetTypedCharacters().Returns("x");
        Draw(frame, keyboard, sink);
        Assert.DoesNotContain(sink.Events, static message => message.Contains("paste🙂", StringComparison.Ordinal));

        frame.Input.GetTypedCharacters().Returns(string.Empty);
        frame.Input.IsKeyDown(GKey.LeftControl).Returns(true);
        frame.Input.IsKeyPressed(GKey.V).Returns(true);
        Draw(frame, keyboard, sink);

        Assert.Equal(["down:ControlLeft:", "down:V:paste🙂", "up:V"], sink.Events.TakeLast(3));
    }

    /// <summary>The release chord frees Studio, releases held game keys and consumes the chord itself.</summary>
    [Fact]
    public void ShiftF1ReleasesGameKeysAndRestoresStudioShortcuts()
    {
        using var frame = new WorkbenchFrame();
        var game = new BufferedInputSource();
        var keyboard = OpenGame(frame, game);
        var studioInvocations = 0;
        frame.Commands.Register(new CommandDescriptor("test.help", "Help", _ => studioInvocations++));
        frame.Shortcuts.Add(new KeyBinding("test.help", GKey.F1, KeyModifiers.Shift));
        keyboard.EndFrame(game, playing: true, gamePanelFocused: true);
        Draw(frame, keyboard, game);

        frame.Input.IsKeyDown(GKey.Right).Returns(true);
        Draw(frame, keyboard, game);
        Assert.True(game.IsKeyDown(Key.Right));

        frame.Input.IsKeyDown(GKey.LeftShift).Returns(true);
        frame.Input.IsKeyPressed(GKey.F1).Returns(true);
        Draw(frame, keyboard, game);
        Assert.False(game.IsKeyDown(Key.Right));
        Assert.True(game.WasKeyReleased(Key.Right));
        Assert.False(game.WasKeyPressed(Key.F1));
        Assert.Equal(0, studioInvocations);

        Draw(frame, keyboard, game);
        Assert.Equal(1, studioInvocations);

        frame.Input.IsKeyPressed(GKey.F1).Returns(false);
        var viewport = WorkbenchFrame.Descendants(frame.Gui.RootNode!).Single(static node => node.Id == "test.game");
        frame.Input.MousePosition.Returns(viewport.Rect.Position + new Vector2(5, 5));
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        Draw(frame, keyboard, game);
        Draw(frame, keyboard, game);
        Assert.True(game.IsKeyDown(Key.Right));

        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        using var other = frame.Shortcuts.CaptureKeyboard(frame.Gui);
        Draw(frame, keyboard, game);
        Assert.False(game.IsKeyDown(Key.Right));
        Assert.True(other.IsActive);
    }

    /// <summary>Clicking away, hiding the panel or pausing releases keys before simulation consumes input.</summary>
    [Theory]
    [InlineData("click")]
    [InlineData("hide")]
    [InlineData("pause")]
    [InlineData("focus")]
    public void LosingTheGameViewportReleasesHeldKeys(string reason)
    {
        using var frame = new WorkbenchFrame();
        var game = new BufferedInputSource();
        var keyboard = OpenGame(frame, game);
        keyboard.EndFrame(game, playing: true, gamePanelFocused: true);
        Draw(frame, keyboard, game);
        frame.Input.IsKeyDown(GKey.Left).Returns(true);
        Draw(frame, keyboard, game);
        Assert.True(game.IsKeyDown(Key.Left));

        if (reason == "click")
        {
            frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        }
        else if (reason == "hide")
        {
            frame.Workbench.TogglePanel("game");
        }

        Draw(frame, keyboard, game, reason != "pause", reason != "focus");
        Assert.False(game.IsKeyDown(Key.Left));
    }

    static GameKeyboardInput OpenGame(WorkbenchFrame frame, BufferedInputSource game)
    {
        var keyboard = new GameKeyboardInput(frame.Shortcuts);
        frame.Panels.Register(new PanelDescriptor("game", "Game", PanelPlacement.Center,
            _ => new KeyboardPanel(gui => keyboard.Render(gui, game))));
        return keyboard;
    }

    static GameKeyboardInput OpenGame(WorkbenchFrame frame, IPlayInputSink sink)
    {
        var keyboard = new GameKeyboardInput(frame.Shortcuts);
        frame.Panels.Register(new PanelDescriptor("game", "Game", PanelPlacement.Center,
            _ => new KeyboardPanel(gui => keyboard.Render(gui, sink))));
        return keyboard;
    }

    static void Draw(WorkbenchFrame frame, GameKeyboardInput keyboard, BufferedInputSource game, bool playing = true,
        bool focused = true)
    {
        frame.Draw();
        keyboard.EndFrame(game, playing, focused);
    }

    static void Draw(WorkbenchFrame frame, GameKeyboardInput keyboard, IPlayInputSink sink, bool playing = true,
        bool focused = true)
    {
        frame.Draw();
        keyboard.EndFrame(sink, playing, focused);
    }

    sealed class RecordingInputSink : IPlayInputSink
    {
        public List<string> Events { get; } = [];
        public void KeyDown(SilkKey key, string? clipboardSnapshot = null) =>
            Events.Add($"down:{key}:{clipboardSnapshot}");
        public void KeyUp(SilkKey key) => Events.Add($"up:{key}");
        public void TypeText(string text) => Events.Add($"text:{text}");
        public void MouseDown(SilkMouseButton button) { }
        public void MouseUp(SilkMouseButton button) { }
        public void MouseMove(Vector2 position) { }
        public void MouseScroll(float amount) { }
        public void TouchDown(int id, Vector2 position) { }
        public void TouchMove(int id, Vector2 position) { }
        public void TouchUp(int id) { }
        public void Clear() { }
    }

    sealed class KeyboardPanel(Action<Gui> render) : IPanel
    {
        public void Render(Gui gui)
        {
            using var area = gui.Node(id: "test.game").Expand().Enter();
            if (gui.Pass == Pass.Pass2Render)
            {
                render(gui);
            }
        }
    }
}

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

    static void Draw(WorkbenchFrame frame, GameKeyboardInput keyboard, BufferedInputSource game, bool playing = true,
        bool focused = true)
    {
        frame.Draw();
        keyboard.EndFrame(game, playing, focused);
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

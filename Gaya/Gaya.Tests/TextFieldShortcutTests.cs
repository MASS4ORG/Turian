namespace Gaya.Tests;

/// <summary>Ctrl+S inside a focused text field commits the field and then saves, the way Unity and Godot behave.</summary>
[Collection(SerialTests.Name)]
public sealed class TextFieldShortcutTests
{
    sealed class Field : IChromeItem
    {
        string text = "";

        public void Render(Gui gui) => gui.TextInput(ref text, id: "field", grabFocus: true).Width(120).Height(24);
    }

    static void Press(IInputHandler input, KeyboardKey key, bool ctrl)
    {
        input.IsKeyPressed(Arg.Any<KeyboardKey>()).Returns(call => call.Arg<KeyboardKey>() == key);
        input.IsKeyDown(Arg.Any<KeyboardKey>()).Returns(call =>
            call.Arg<KeyboardKey>() == KeyboardKey.LeftControl && ctrl);
    }

    /// <summary>Save runs once, a frame after the field released focus; Ctrl+Z and typing stay in the field.</summary>
    [Fact]
    public void SaveCommitsTheFocusedFieldThenRuns()
    {
        using var frame = new WorkbenchFrame();
        var saved = 0;
        var undone = 0;
        frame.Commands.Register(new CommandDescriptor("test.save", "Save", _ => saved++));
        frame.Commands.Register(new CommandDescriptor("test.undo", "Undo", _ => undone++));
        frame.Shortcuts.Add(new KeyBinding("test.save", KeyboardKey.S, KeyModifiers.Ctrl) { WorksInTextInput = true });
        frame.Shortcuts.Add(new KeyBinding("test.undo", KeyboardKey.Z, KeyModifiers.Ctrl));
        frame.Chrome.Register(new ChromeDescriptor("test.field", ChromeSlot.TopBar, static _ => new Field(), 24));
        frame.Draw();
        frame.Draw();
        Assert.True(frame.Gui.Focus.IsTextInputFocused);

        Press(frame.Input, KeyboardKey.Z, ctrl: true);
        frame.Draw();
        Press(frame.Input, KeyboardKey.F12, ctrl: false);
        frame.Draw();
        Assert.Equal(0, undone);
        Assert.Equal(0, saved);

        Press(frame.Input, KeyboardKey.S, ctrl: true);
        frame.Draw();
        Press(frame.Input, KeyboardKey.F12, ctrl: false);
        Assert.Equal(0, saved);
        frame.Draw();
        Assert.Equal(1, saved);
        frame.Draw();
        Assert.Equal(1, saved);
    }

    sealed class OnceFocusedField : IChromeItem
    {
        string text = "";
        bool grabbed;

        public void Render(Gui gui)
        {
            gui.TextInput(ref text, id: "field", grabFocus: !grabbed).Width(120).Height(24);
            grabbed |= gui.Pass == Pass.Pass2Render;
        }
    }

    /// <summary>After Save the field that released focus to commit takes it back, so typing goes on.</summary>
    [Fact]
    public void TheCommittedFieldIsFocusedAgainAfterTheCommand()
    {
        using var frame = new WorkbenchFrame();
        var saved = 0;
        frame.Commands.Register(new CommandDescriptor("test.save", "Save", _ => saved++));
        frame.Shortcuts.Add(new KeyBinding("test.save", KeyboardKey.S, KeyModifiers.Ctrl) { WorksInTextInput = true });
        frame.Chrome.Register(
            new ChromeDescriptor("test.field", ChromeSlot.TopBar, static _ => new OnceFocusedField(), 24));
        frame.Draw();
        frame.Draw();
        var field = frame.Gui.Focus.CurrentFocusedId;
        Assert.True(frame.Gui.Focus.IsTextInputFocused);

        Press(frame.Input, KeyboardKey.S, ctrl: true);
        frame.Draw();
        Press(frame.Input, KeyboardKey.F12, ctrl: false);
        frame.Draw();
        frame.Draw();

        Assert.Equal(1, saved);
        Assert.Equal(field, frame.Gui.Focus.CurrentFocusedId);
    }

    /// <summary>Escape cancels an armed chord, and capturing a new binding suppresses dispatch.</summary>
    [Fact]
    public void EscapeAndCaptureDoNotRunCommands()
    {
        using var frame = new WorkbenchFrame();
        var saved = 0;
        frame.Commands.Register(new CommandDescriptor("test.save", "Save", _ => saved++));
        frame.Shortcuts.Add(new KeyBinding("test.save", KeyboardKey.S, KeyModifiers.Ctrl));
        Press(frame.Input, KeyboardKey.Escape, ctrl: false);
        frame.Draw();
        frame.Shortcuts.IsCapturing = true;
        Press(frame.Input, KeyboardKey.S, ctrl: true);
        frame.Draw();
        frame.Shortcuts.IsCapturing = false;
        Assert.Equal(0, saved);

        frame.Draw();
        Assert.Equal(1, saved);
    }
}

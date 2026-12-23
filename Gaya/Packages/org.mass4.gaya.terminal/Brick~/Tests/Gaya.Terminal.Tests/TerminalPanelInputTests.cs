using static Gaya.Terminal.Tests.PanelHarness;
using GMouseButton = Guinevere.MouseButton;

namespace Gaya.Terminal.Tests;

/// <summary>Keys, text, selection, clipboard, mouse and history in the terminal panel.</summary>
[Collection(SerialTests.Name)]
public sealed class TerminalPanelInputTests
{
    const KeyboardKey Ctrl = KeyboardKey.LeftControl;
    const KeyboardKey Shift = KeyboardKey.LeftShift;
    const KeyboardKey Alt = KeyboardKey.LeftAlt;

    /// <summary>Every keystroke reaches the program once, as its text or as its key.</summary>
    [Fact]
    public async Task EveryKeystrokeReachesTheProgramOnce()
    {
        using var terminal = new PanelHarness();
        await terminal.Open();

        terminal.Input.GetTypedCharacters().Returns("a", "");
        terminal.Press(KeyboardKey.A);
        terminal.Input.GetTypedCharacters().Returns("");
        await terminal.Shows("readya");

        terminal.Press(KeyboardKey.Enter);
        terminal.Press(KeyboardKey.C, Ctrl);
        terminal.Press(KeyboardKey.B, Alt);
        terminal.Press(KeyboardKey.D1, Alt, Shift);
        terminal.Press(KeyboardKey.Tab);
        terminal.Press(KeyboardKey.Up);
        terminal.Press(KeyboardKey.F5);
        terminal.Press(KeyboardKey.Home);
        terminal.Press(KeyboardKey.KeyPadEnter);
        terminal.Press(KeyboardKey.Backspace);
        await terminal.Shows("readya^M^C^[b^[!        ^[[A^[[15~^[[H^M^?");

        // AltGr reads as the right Alt, and only its character is sent.
        terminal.Input.GetTypedCharacters().Returns("@", "");
        terminal.Press(KeyboardKey.D2, KeyboardKey.RightAlt);
        terminal.Input.GetTypedCharacters().Returns("");
        terminal.Type("é€");
        terminal.Press(KeyboardKey.Q);
        terminal.Type(".");
        await terminal.Shows("^?@M-CM-)M-bM-^BM-,.");
        Assert.DoesNotContain("aa", terminal.Text, StringComparison.Ordinal);
        Assert.True(terminal.Frame.Gui.HasFocus(TerminalView.Id));
    }

    /// <summary>Text is selected by dragging and clicking, copied and pasted by keys and menu.</summary>
    [Fact]
    public async Task TextIsSelectedCopiedAndPasted()
    {
        using var terminal = new PanelHarness("printf 'alpha beta\\r\\nready'; stty raw -echo; exec cat -v");
        await terminal.Open();

        terminal.MoveTo(terminal.Cell(0, 0));
        terminal.Draw();
        terminal.Hold(GMouseButton.Left, true, true);
        terminal.Draw();
        terminal.Hold(GMouseButton.Left, true);
        terminal.MoveTo(terminal.Cell(4, 0));
        terminal.Draw(2);
        terminal.Hold(GMouseButton.Left, false);
        terminal.Draw(2);
        terminal.Press(KeyboardKey.C, Ctrl, Shift);
        Assert.Equal("alpha", terminal.Clipboard[^1]);

        terminal.ClickCell(7, 0);
        terminal.ClickCell(7, 0);
        terminal.Press(KeyboardKey.Insert, Ctrl);
        Assert.Equal("beta", terminal.Clipboard[^1]);
        terminal.ClickCell(7, 0);
        terminal.Press(KeyboardKey.C, Ctrl, Shift);
        Assert.Equal("alpha beta", terminal.Clipboard[^1]);

        terminal.Input.GetClipboardText().Returns("pasted\u001b[201~");
        terminal.Press(KeyboardKey.V, Ctrl, Shift);
        terminal.Press(KeyboardKey.Insert, Shift);
        await terminal.Shows("readypasted [201~pasted [201~");
        Assert.False(terminal.Session.Screen.HasSelection);

        // The context menu: Select All, then Copy.
        terminal.ClickCell(3, 3, GMouseButton.Right);
        terminal.Click($"/menubar/{Panel}/view/menu/v0/i2");
        terminal.ClickCell(3, 3, GMouseButton.Right);
        terminal.Click($"/menubar/{Panel}/view/menu/v0/i0");
        Assert.Contains("alpha beta", terminal.Clipboard[^1], StringComparison.Ordinal);
    }

    /// <summary>The wheel, the scrollbar and the page keys move through the history; typing returns.</summary>
    [Fact]
    public async Task TheHistoryScrollsAndTypingReturns()
    {
        using var terminal = new PanelHarness(
            "i=0; while [ $i -lt 200 ]; do echo line$i; i=$((i+1)); done; stty raw -echo; printf ready; exec cat -v");
        await terminal.Open();
        long Offset() => terminal.Session.Screen.Scrollbar.Offset;
        var bottom = Offset();
        Assert.True(bottom > 100);

        terminal.Wheel(1f);
        Assert.Equal(bottom - 3, Offset());
        terminal.Press(KeyboardKey.PageUp, Shift);
        Assert.True(Offset() < bottom - 3);
        terminal.Press(KeyboardKey.PageDown, Shift);
        Assert.Equal(bottom - 3, Offset());
        terminal.Type("x");
        Assert.Equal(bottom, Offset());

        var view = terminal.Find(TerminalView.Id)!.Rect;
        terminal.Click(new Vector2(view.X + view.W - 3f, view.Y + 3f));
        Assert.True(Offset() < bottom);
        terminal.Type("x");
        terminal.MoveTo(new Vector2(view.X + view.W - 3f, view.Y + view.H - 3f));
        terminal.Draw();
        terminal.Hold(GMouseButton.Left, true, true);
        terminal.Draw();
        terminal.Hold(GMouseButton.Left, true);
        terminal.MoveTo(new Vector2(view.X + view.W - 3f, view.Y - 200f));
        terminal.Draw(2);
        Assert.Equal(0, Offset());
        terminal.Hold(GMouseButton.Left, false);

        // Dragging a selection above the grid scrolls towards it.
        terminal.Type("x");
        terminal.MoveTo(terminal.Cell(3, 2));
        terminal.Draw();
        terminal.Hold(GMouseButton.Left, true, true);
        terminal.Draw();
        terminal.Hold(GMouseButton.Left, true);
        terminal.MoveTo(new Vector2(view.X + 20f, view.Y - 30f));
        terminal.Draw(4);
        terminal.Hold(GMouseButton.Left, false);
        terminal.Draw();
        Assert.True(Offset() < bottom);
        Assert.True(terminal.Session.Screen.HasSelection);
    }

    /// <summary>A program that tracks the mouse gets it, unless Shift is held; a full screen one gets arrows.</summary>
    [Fact]
    public async Task ProgramsThatTrackTheMouseGetIt()
    {
        using var terminal = new PanelHarness(
            "printf '\\033[?1000h\\033[?1006h'; stty raw -echo; printf ready; exec cat -v");
        await terminal.Open();

        terminal.ClickCell(2, 3);
        terminal.ClickCell(2, 3, GMouseButton.Right);
        terminal.Wheel(-1f);
        await terminal.Shows("^[[<0;3;4M^[[<0;3;4m^[[<2;3;4M^[[<2;3;4m^[[<65;3;4M");

        terminal.Input.IsKeyDown(Shift).Returns(true);
        terminal.ClickCell(1, 0);
        terminal.ClickCell(1, 0);
        terminal.Input.IsKeyDown(Shift).Returns(false);
        Assert.True(terminal.Session.Screen.HasSelection);

        using var pager = new PanelHarness("printf '\\033[?1049h'; stty raw -echo; printf ready; exec cat -v");
        await pager.Open();
        pager.Wheel(1f);
        await pager.Shows("ready^[[A^[[A^[[A");
    }

    /// <summary>Only the focused terminal may set the clipboard, and only when the setting allows it.</summary>
    [Fact]
    public async Task ProgramsSetTheClipboardOnlyWhenFocusedAndAllowed()
    {
        const string copy = "printf '\\033]52;c;aGVsbG8=\\007'";
        using var terminal = new PanelHarness(
            $"stty -echo; printf ready; while read line; do {copy}; echo $line; done");
        await terminal.Open();

        terminal.Session.SendText("1\n");
        await terminal.Shows("1");
        terminal.Draw(2);
        Assert.Equal(["hello"], terminal.Clipboard);

        terminal.Settings.AllowClipboardWrite = false;
        terminal.Session.SendText("2\n");
        await terminal.Shows("2");
        terminal.Settings.AllowClipboardWrite = true;
        terminal.Frame.Gui.Focus.ClearFocus();
        terminal.Draw(2);
        terminal.Session.SendText("3\n");
        await terminal.Shows("3");
        Assert.Single(terminal.Clipboard);
    }

    /// <summary>A program that asked for focus reports gets exactly one for every change.</summary>
    [Fact]
    public async Task FocusChangesAreReportedOnce()
    {
        using var terminal = new PanelHarness("printf '\\033[?1004h'; stty raw -echo; printf ready; exec cat -v");
        await terminal.Open();
        await terminal.Shows("ready^[[I");

        terminal.Frame.Gui.Focus.ClearFocus();
        terminal.Draw(3);
        await terminal.Shows("^[[O");
        terminal.ClickCell(5, 5);
        terminal.Draw(3);
        terminal.Type("z");
        await terminal.Shows("z");

        Assert.Equal("ready^[[I^[[O^[[Iz", terminal.Text.Trim());
    }

    /// <summary>While a terminal has the keyboard studio shortcuts stay out unless marked for it.</summary>
    [Fact]
    public async Task StudioShortcutsStayOutOfTheTerminal()
    {
        using var terminal = new PanelHarness();
        var saved = 0;
        var toggled = 0;
        terminal.Frame.Commands.Register(new CommandDescriptor("test.save", "Save", _ => saved++));
        terminal.Frame.Commands.Register(new CommandDescriptor("test.toggle", "Toggle", _ => toggled++));
        terminal.Frame.Shortcuts.Add(new KeyBinding("test.save", KeyboardKey.S, KeyModifiers.Ctrl)
        { WorksInTextInput = true });
        terminal.Frame.Shortcuts.Add(new KeyBinding("test.toggle", KeyboardKey.GraveAccent, KeyModifiers.Ctrl)
        { WorksInTextInput = true, WorksInRawInput = true });
        await terminal.Open();

        terminal.Press(KeyboardKey.S, Ctrl);
        terminal.Press(KeyboardKey.GraveAccent, Ctrl);
        terminal.Type("z");
        await terminal.Shows("ready^Sz");

        Assert.Equal(0, saved);
        Assert.Equal(1, toggled);
        Assert.True(terminal.Frame.Gui.HasFocus(TerminalView.Id));
    }
}

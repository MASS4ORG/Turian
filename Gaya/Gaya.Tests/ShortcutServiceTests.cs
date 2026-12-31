namespace Gaya.Tests;

/// <summary>
/// Covers the shortcut layer: how a key sequence reads and prints, how a user override replaces a
/// contributed binding, how a focused panel selects between two bindings on the same keys, and what
/// counts as a conflict.
/// </summary>
public class ShortcutServiceTests
{
    const string panel = "gaya.test.panel";

    /// <summary>Keyboard capture can change owners without dropping pointer or clipboard access.</summary>
    [Fact]
    public void KeyboardCaptureMasksTheGuiAndKeepsPointerAndClipboardInput()
    {
        var input = Substitute.For<IInputHandler>();
        var gui = new Gui { Input = input };
        var shortcuts = new ShortcutService(NullLogger.Instance);
        input.IsAnyKeyDown.Returns(true);
        input.IsKeyUp(KeyboardKey.A).Returns(true);
        input.GetTypedCharacters().Returns("a");
        input.MouseDelta.Returns(new Vector2(2, 3));
        input.PrevMousePosition.Returns(new Vector2(4, 5));
        input.IsMouseButtonUp(GMouseButton.Left).Returns(true);
        input.GetClipboardText().Returns("clipboard");

        using var first = shortcuts.CaptureKeyboard(gui);
        var second = shortcuts.CaptureKeyboard(gui);
        Assert.False(first.IsActive);
        Assert.Same(input, second.Input);
        Assert.False(gui.Input.IsAnyKeyDown);
        Assert.False(gui.Input.IsKeyUp(KeyboardKey.A));
        Assert.Empty(gui.Input.GetTypedCharacters());
        Assert.Equal(new Vector2(2, 3), gui.Input.MouseDelta);
        Assert.Equal(new Vector2(4, 5), gui.Input.PrevMousePosition);
        Assert.True(gui.Input.IsMouseButtonUp(GMouseButton.Left));
        Assert.Equal("clipboard", gui.Input.GetClipboardText());
        gui.Input.SetClipboardText("updated");
        input.Received().SetClipboardText("updated");

        second.Dispose();
        Assert.False(gui.Input.IsAnyKeyDown);
        gui.Time.Update(0.016);
        Assert.True(gui.Input.IsAnyKeyDown);
        Assert.True(gui.Input.IsKeyUp(KeyboardKey.A));
    }

    /// <summary>Verifies that a printed keystroke parses back to the same key and modifiers.</summary>
    [Theory]
    [InlineData("Ctrl+S", KeyboardKey.S, KeyModifiers.Ctrl)]
    [InlineData("ctrl+shift+s", KeyboardKey.S, KeyModifiers.Ctrl | KeyModifiers.Shift)]
    [InlineData("F2", KeyboardKey.F2, KeyModifiers.None)]
    [InlineData("Ctrl+,", KeyboardKey.Comma, KeyModifiers.Ctrl)]
    [InlineData("Alt+1", KeyboardKey.D1, KeyModifiers.Alt)]
    public void StrokesParseFromTheFormTheyPrint(string text, KeyboardKey key, KeyModifiers modifiers)
    {
        Assert.True(KeyStroke.TryParse(text, out var stroke));
        Assert.Equal(new KeyStroke(key, modifiers), stroke);
        Assert.True(KeyStroke.TryParse(stroke.ToString(), out var round));
        Assert.Equal(stroke, round);
    }

    /// <summary>Rejects malformed keystroke descriptions.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+S")]
    [InlineData("NotAKey")]
    public void NonsenseIsNotAStroke(string text) => Assert.False(KeyStroke.TryParse(text, out _));

    /// <summary>A chord prints its two strokes comma-separated, and reads back the same way.</summary>
    [Fact]
    public void ChordsRoundTripThroughTheirDisplayForm()
    {
        var binding = new KeyBinding("cmd", new KeyStroke(KeyboardKey.K, KeyModifiers.Ctrl),
            new KeyStroke(KeyboardKey.S, KeyModifiers.Ctrl));

        Assert.Equal("Ctrl+K, Ctrl+S", binding.Display);
        Assert.True(KeyBinding.TryParseSequence(binding.Display, out var strokes));
        Assert.Equal(binding.Stroke, strokes.First);
        Assert.Equal(binding.Second, strokes.Second);
    }

    /// <summary>Dispatches a matching single-stroke binding.</summary>
    [Fact]
    public void ASingleStrokeRunsItsCommand()
    {
        var shortcuts = Service(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl));

        Assert.Equal("save", shortcuts.Dispatch(Keys(KeyboardKey.S, KeyModifiers.Ctrl), ShortcutContexts.Global));
    }

    /// <summary>Modifiers are matched exactly, so Ctrl+Shift+S never also fires Ctrl+S.</summary>
    [Fact]
    public void AnExtraModifierIsADifferentSequence()
    {
        var shortcuts = Service(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl));

        Assert.Null(shortcuts.Dispatch(Keys(KeyboardKey.S, KeyModifiers.Ctrl | KeyModifiers.Shift),
            ShortcutContexts.Global));
    }

    /// <summary>The first stroke of a chord arms it and runs nothing; the second completes it.</summary>
    [Fact]
    public void AChordNeedsBothStrokes()
    {
        var shortcuts = Service(new KeyBinding("shortcuts",
            new KeyStroke(KeyboardKey.K, KeyModifiers.Ctrl), new KeyStroke(KeyboardKey.S, KeyModifiers.Ctrl)));

        Assert.Null(shortcuts.Dispatch(Keys(KeyboardKey.K, KeyModifiers.Ctrl), ShortcutContexts.Global));
        Assert.Equal("shortcuts",
            shortcuts.Dispatch(Keys(KeyboardKey.S, KeyModifiers.Ctrl), ShortcutContexts.Global));
    }

    /// <summary>A stroke that completes nothing cancels the armed chord rather than being swallowed.</summary>
    [Fact]
    public void AnUnmatchedSecondStrokeCancelsTheChord()
    {
        var shortcuts = Service(
            new KeyBinding("shortcuts", new KeyStroke(KeyboardKey.K, KeyModifiers.Ctrl),
                new KeyStroke(KeyboardKey.T, KeyModifiers.Ctrl)),
            new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl));

        shortcuts.Dispatch(Keys(KeyboardKey.K, KeyModifiers.Ctrl), ShortcutContexts.Global);
        Assert.Equal("save", shortcuts.Dispatch(Keys(KeyboardKey.S, KeyModifiers.Ctrl), ShortcutContexts.Global));
        Assert.True(shortcuts.Pending.IsNone);
    }

    /// <summary>A panel-scoped binding only fires while that panel is the focused one.</summary>
    [Fact]
    public void APanelBindingNeedsItsPanelFocused()
    {
        var shortcuts = Service(new KeyBinding("delete", KeyboardKey.Delete, KeyModifiers.None, panel));

        Assert.Null(shortcuts.Dispatch(Keys(KeyboardKey.Delete), ShortcutContexts.Global));
        Assert.Equal("delete", shortcuts.Dispatch(Keys(KeyboardKey.Delete), panel));
    }

    /// <summary>With both bound to the same keys, the focused panel's binding wins over the global one.</summary>
    [Fact]
    public void ThePanelBindingShadowsTheGlobalOne()
    {
        var shortcuts = Service(
            new KeyBinding("global", KeyboardKey.D, KeyModifiers.Ctrl),
            new KeyBinding("scoped", KeyboardKey.D, KeyModifiers.Ctrl, panel));

        Assert.Equal("global", shortcuts.Dispatch(Keys(KeyboardKey.D, KeyModifiers.Ctrl), ShortcutContexts.Global));
        Assert.Equal("scoped", shortcuts.Dispatch(Keys(KeyboardKey.D, KeyModifiers.Ctrl), panel));
    }

    /// <summary>Confirms that a user rebind replaces the contributed shortcut.</summary>
    [Fact]
    public void AnOverrideReplacesTheContributedBinding()
    {
        var shortcuts = Service(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl));
        shortcuts.Rebind("save", new KeyStroke(KeyboardKey.F4, KeyModifiers.Alt));

        Assert.Null(shortcuts.Dispatch(Keys(KeyboardKey.S, KeyModifiers.Ctrl), ShortcutContexts.Global));
        Assert.Equal("save", shortcuts.Dispatch(Keys(KeyboardKey.F4, KeyModifiers.Alt), ShortcutContexts.Global));
        Assert.Equal("Alt+F4", shortcuts.DisplayFor("save"));
        Assert.True(shortcuts.Entries.Single().IsModified);
    }

    /// <summary>A command keeps every declared stroke, without duplicates, and a rebinding replaces them all.</summary>
    [Fact]
    public void ACommandMayDeclareSeveralStrokes()
    {
        var shift = new KeyBinding("redo", KeyboardKey.Z, KeyModifiers.Ctrl | KeyModifiers.Shift);
        var shortcuts = Service(shift, new KeyBinding("redo", KeyboardKey.Y, KeyModifiers.Ctrl), shift);

        Assert.Equal(2, shortcuts.Entries.Count);
        Assert.Empty(shortcuts.Conflicts);
        Assert.Equal("Ctrl+Shift+Z", shortcuts.DisplayFor("redo"));
        var first = Keys(KeyboardKey.Z, KeyModifiers.Ctrl | KeyModifiers.Shift);
        Assert.Equal("redo", shortcuts.Dispatch(first, ShortcutContexts.Global));
        Assert.Equal("redo", shortcuts.Dispatch(Keys(KeyboardKey.Y, KeyModifiers.Ctrl), ShortcutContexts.Global));

        shortcuts.Rebind("redo", new KeyStroke(KeyboardKey.F4));

        Assert.Null(shortcuts.Dispatch(Keys(KeyboardKey.Y, KeyModifiers.Ctrl), ShortcutContexts.Global));
        Assert.Equal("redo", shortcuts.Dispatch(Keys(KeyboardKey.F4), ShortcutContexts.Global));
        Assert.Equal(["F4", ""], shortcuts.Entries.Select(static entry => entry.Display));

        shortcuts.Reset("redo");

        Assert.Equal("redo", shortcuts.Dispatch(Keys(KeyboardKey.Y, KeyModifiers.Ctrl), ShortcutContexts.Global));
    }

    /// <summary>Rebinding to the empty stroke unbinds a command without giving it other keys.</summary>
    [Fact]
    public void ACommandCanBeUnbound()
    {
        var shortcuts = Service(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl));
        shortcuts.Rebind("save", KeyStroke.None);

        Assert.Null(shortcuts.Dispatch(Keys(KeyboardKey.S, KeyModifiers.Ctrl), ShortcutContexts.Global));
        Assert.Equal(string.Empty, shortcuts.DisplayFor("save"));
    }

    /// <summary>Confirms that resetting a binding restores its contributed default.</summary>
    [Fact]
    public void ResetRestoresWhatWasContributed()
    {
        var shortcuts = Service(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl));
        shortcuts.Rebind("save", new KeyStroke(KeyboardKey.F4, KeyModifiers.Alt));
        shortcuts.Reset("save");

        Assert.Equal("Ctrl+S", shortcuts.DisplayFor("save"));
        Assert.False(shortcuts.Entries.Single().IsModified);
    }

    /// <summary>Two commands on the same keys in the same context clash; in different panels they do not.</summary>
    [Fact]
    public void OnlyOverlappingContextsConflict()
    {
        var separate = Service(
            new KeyBinding("tree", KeyboardKey.Delete, KeyModifiers.None, "panel.a"),
            new KeyBinding("assets", KeyboardKey.Delete, KeyModifiers.None, "panel.b"));

        Assert.Empty(separate.Conflicts);

        var clashing = Service(
            new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl),
            new KeyBinding("other", KeyboardKey.S, KeyModifiers.Ctrl));

        var conflict = Assert.Single(clashing.Conflicts);
        Assert.Equal("Ctrl+S", conflict.Display);
        Assert.Equal(["other", "save"], conflict.CommandIds.Order());
    }

    /// <summary>A global binding does clash with a panel's, because it also fires inside that panel.</summary>
    [Fact]
    public void AGlobalBindingClashesWithAPanelScopedOne()
    {
        var shortcuts = Service(
            new KeyBinding("global", KeyboardKey.D, KeyModifiers.Ctrl),
            new KeyBinding("scoped", KeyboardKey.D, KeyModifiers.Ctrl, panel));

        Assert.Single(shortcuts.Conflicts);
        Assert.Equal(["global"], shortcuts.ConflictsFor("scoped", new KeyStroke(KeyboardKey.D, KeyModifiers.Ctrl)));
        Assert.Empty(shortcuts.ConflictsFor("scoped", new KeyStroke(KeyboardKey.G, KeyModifiers.Ctrl)));
    }

    /// <summary>A fallback binding fires only while the command that owns the keys cannot run.</summary>
    [Fact]
    public void AFallbackBindingYieldsToACommandThatCanRun()
    {
        var shortcuts = Service(
            new KeyBinding("owner", KeyboardKey.F5),
            new KeyBinding("fallback", KeyboardKey.F5) { IsFallback = true });
        var runnable = new HashSet<string> { "owner", "fallback" };
        shortcuts.CanExecute = runnable.Contains;

        Assert.Equal("owner", shortcuts.Dispatch(Keys(KeyboardKey.F5), ShortcutContexts.Global));

        runnable.Remove("owner");
        Assert.Equal("fallback", shortcuts.Dispatch(Keys(KeyboardKey.F5), ShortcutContexts.Global));

        runnable.Remove("fallback");
        Assert.Equal("owner", shortcuts.Dispatch(Keys(KeyboardKey.F5), ShortcutContexts.Global));
    }

    /// <summary>Without a guard every command can run, so the owner keeps its keys; a failing guard counts as unable.</summary>
    [Fact]
    public void AFallbackBindingNeedsAGuardToTakeTheKeys()
    {
        var shortcuts = Service(
            new KeyBinding("fallback", KeyboardKey.F5) { IsFallback = true },
            new KeyBinding("owner", KeyboardKey.F5));

        Assert.Equal("owner", shortcuts.Dispatch(Keys(KeyboardKey.F5), ShortcutContexts.Global));

        shortcuts.CanExecute = static id => id == "fallback" ? true : throw new InvalidOperationException("not ready");
        Assert.Equal("fallback", shortcuts.Dispatch(Keys(KeyboardKey.F5), ShortcutContexts.Global));
    }

    /// <summary>A fallback sharing keys with one command is no conflict; two firm commands still are.</summary>
    [Fact]
    public void AFallbackBindingIsNoConflict()
    {
        var shortcuts = Service(
            new KeyBinding("owner", KeyboardKey.F5),
            new KeyBinding("fallback", KeyboardKey.F5) { IsFallback = true });
        Assert.Empty(shortcuts.Conflicts);

        shortcuts.Add(new KeyBinding("rival", KeyboardKey.F5));
        Assert.Single(shortcuts.Conflicts);
    }

    /// <summary>A stored sequence that no longer reads as one leaves the contributed binding in force.</summary>
    [Fact]
    public void AnUnreadableOverrideFallsBackToTheDefault()
    {
        var shortcuts = Service(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl));
        shortcuts.Rebind("save", new KeyStroke(KeyboardKey.F4));

        var page = Assert.IsType<ShortcutOverrides>(StoredPage(shortcuts));
        page.Bindings["save"] = "Ctrl+Nonsense";

        Assert.Equal("Ctrl+S", shortcuts.DisplayFor("save"));
    }

    /// <summary>A text field keeps plain keys and editing chords; only a binding that works in text input fires.</summary>
    [Fact]
    public void ATextFieldSwallowsEverythingButBindingsThatWorkInTextInput()
    {
        var shortcuts = Service(
            new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl) { WorksInTextInput = true },
            new KeyBinding("undo", KeyboardKey.Z, KeyModifiers.Ctrl),
            new KeyBinding("rename", KeyboardKey.F2));

        Assert.Null(shortcuts.DispatchFrame(Keys(KeyboardKey.Z, KeyModifiers.Ctrl), ShortcutContexts.Global, true,
            out var undoCommit));
        Assert.Null(shortcuts.DispatchFrame(Keys(KeyboardKey.F2), ShortcutContexts.Global, true, out var f2Commit));
        Assert.Null(shortcuts.DispatchFrame(Keys(KeyboardKey.S), ShortcutContexts.Global, true, out var typeCommit));
        Assert.False(undoCommit || f2Commit || typeCommit);
        Assert.Null(shortcuts.DispatchFrame(Keys(KeyboardKey.A), ShortcutContexts.Global, false, out _));
    }

    /// <summary>Ctrl+S in a text field asks the field to commit, then runs Save on the next frame only.</summary>
    [Fact]
    public void SaveInATextFieldCommitsFirstThenRunsOnTheNextFrame()
    {
        var shortcuts = Service(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl) { WorksInTextInput = true });

        var first = shortcuts.DispatchFrame(Keys(KeyboardKey.S, KeyModifiers.Ctrl), ShortcutContexts.Global, true,
            out var commit);
        var second = shortcuts.DispatchFrame(Keys(KeyboardKey.F12), ShortcutContexts.Global, false, out var again);
        var third = shortcuts.DispatchFrame(Keys(KeyboardKey.F12), ShortcutContexts.Global, false, out _);

        Assert.Null(first);
        Assert.True(commit);
        Assert.Equal("save", second);
        Assert.False(again);
        Assert.Null(third);
    }

    /// <summary>Outside a text field the frame dispatch is the ordinary one, and a continuous binding never defers.</summary>
    [Fact]
    public void WithoutATextFieldTheFrameDispatchIsOrdinary()
    {
        var shortcuts = Service(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl),
            new KeyBinding("move", KeyboardKey.W) { IsContinuous = true, WorksInTextInput = true });

        Assert.Equal("save", shortcuts.DispatchFrame(Keys(KeyboardKey.S, KeyModifiers.Ctrl), ShortcutContexts.Global,
            false, out var commit));
        Assert.False(commit);
        Assert.Null(shortcuts.DispatchFrame(Keys(KeyboardKey.W), ShortcutContexts.Global, true, out commit));
        Assert.False(commit);
    }

    static ShortcutService Service(params KeyBinding[] bindings)
    {
        var settings = Substitute.For<IEditorSettings>();
        var service = new ShortcutService(NullLogger.Instance, settings);

        foreach (var binding in bindings)
        {
            service.Add(binding);
        }

        return service;
    }

    /// <summary>The overrides object the service registered as its settings page and writes through.</summary>
    static object StoredPage(ShortcutService service) =>
        service.GetType()
            .GetField("overrides", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(service)!;

    /// <summary>An input handler reporting exactly one key press with the given modifiers held.</summary>
    static IInputHandler Keys(KeyboardKey key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var input = Substitute.For<IInputHandler>();
        input.IsKeyPressed(Arg.Any<KeyboardKey>()).Returns(call => call.Arg<KeyboardKey>() == key);
        input.IsKeyDown(Arg.Any<KeyboardKey>()).Returns(call => call.Arg<KeyboardKey>() switch
        {
            KeyboardKey.LeftControl or KeyboardKey.RightControl => modifiers.HasFlag(KeyModifiers.Ctrl),
            KeyboardKey.LeftShift or KeyboardKey.RightShift => modifiers.HasFlag(KeyModifiers.Shift),
            KeyboardKey.LeftAlt or KeyboardKey.RightAlt => modifiers.HasFlag(KeyModifiers.Alt),
            _ => false,
        });

        return input;
    }

    /// <summary>
    /// A control that takes every key lets only the bindings marked for it fire, at once and without committing.
    /// </summary>
    [Fact]
    public void RawInputFiresOnlyItsOwnBindingsAndCommitsNothing()
    {
        var shortcuts = new ShortcutService(NullLogger.Instance);
        shortcuts.Add(new KeyBinding("save", KeyboardKey.S, KeyModifiers.Ctrl) { WorksInTextInput = true });
        shortcuts.Add(new KeyBinding("toggle", KeyboardKey.K, KeyModifiers.Ctrl) { WorksInRawInput = true });
        var input = Substitute.For<IInputHandler>();
        input.IsKeyDown(KeyboardKey.LeftControl).Returns(true);

        string? Press(KeyboardKey key, out bool commit)
        {
            input.IsKeyPressed(Arg.Any<KeyboardKey>()).Returns(call => call.Arg<KeyboardKey>() == key);
            return shortcuts.DispatchFrame(input, panel, true, out commit, rawInput: true);
        }

        Assert.Null(Press(KeyboardKey.S, out var commit));
        Assert.False(commit);
        Assert.Equal("toggle", Press(KeyboardKey.K, out commit));
        Assert.False(commit);
    }
}

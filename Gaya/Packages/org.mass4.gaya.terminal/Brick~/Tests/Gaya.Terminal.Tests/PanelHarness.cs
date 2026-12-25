using GMouseButton = Guinevere.MouseButton;

namespace Gaya.Terminal.Tests;

/// <summary>The terminal panel in a headless workbench, over shells that print what they receive.</summary>
sealed class PanelHarness : IDisposable
{
    public const string Panel = TerminalService.PanelId;

    /// <summary>A raw terminal that shows every byte it gets, control ones spelled out.</summary>
    public const string Echo = "stty raw -echo; printf ready; LC_ALL=C exec cat -v";

    readonly List<string> _clipboard = [];

    public PanelHarness(string script = Echo)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses /bin/sh.");
        Shells =
        [
            new TerminalShell("sh", "sh", new ProcessLaunch("/bin/sh", ["-c", script], null, null)),
            new TerminalShell("other", "other", new ProcessLaunch("/bin/sh", ["-c", Echo], null, null)),
        ];
        var host = Substitute.For<IShellHost>();
        host.When(shell => shell.ShowPanel(Panel)).Do(_ => Frame.Workbench.ShowPanel(Panel));
        host.When(shell => shell.ClosePanel(Panel)).Do(_ => Frame.Workbench.ClosePanel(Panel));
        Service = new TerminalService(Settings, NullLogger.Instance, Workspace, host, notifications: Notifications,
            findShells: () => Shells);
        View = new TerminalPanel(Service, Opener, NullLogger.Instance, notifications: Notifications,
            shortcuts: Frame.Shortcuts, openExternal: target =>
            {
                External.Add(target);
                return !target.Contains("refused", StringComparison.Ordinal);
            });
        Frame.Shortcuts.RawKeyboardFocus = TerminalView.Id;
        Input.IsMouseButtonUp(Arg.Any<GMouseButton>()).Returns(true);
        Input.When(input => input.SetClipboardText(Arg.Any<string>())).Do(call => _clipboard.Add(call.Arg<string>()));
        Frame.Panels.Register(new PanelDescriptor(Panel, "Terminal", PanelPlacement.Center, _ => View)
        { OpenByDefault = false });
    }

    public WorkbenchFrame Frame { get; } = new();

    public IInputHandler Input => Frame.Input;

    public TerminalSettings Settings { get; } = new() { CursorBlink = false };

    public WorkspaceContext Workspace { get; } = new();

    public INotifications Notifications { get; } = Substitute.For<INotifications>();

    public ISourceOpener Opener { get; } = Substitute.For<ISourceOpener>();

    public List<string> External { get; } = [];

    public IReadOnlyList<TerminalShell> Shells { get; set; }

    public TerminalService Service { get; }

    public TerminalPanel View { get; }

    public IReadOnlyList<string> Clipboard => _clipboard;

    public TerminalSession Session => Service.Active!.Session;

    public string Text => Session.Snapshot().Text();

    public void Dispose()
    {
        Service.Dispose();
        Frame.Dispose();
    }

    public void Draw(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
        {
            Frame.Draw();
        }
    }

    public async Task Shows(string text)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        var shown = "";
        while (!shown.Contains(text, StringComparison.Ordinal))
        {
            Assert.True(DateTime.UtcNow < deadline, $"Expected {text} in: {shown}");
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Draw();
            shown = Service.Active is null ? "" : Text.Replace("\n", "", StringComparison.Ordinal);
        }
    }

    /// <summary>Shows the panel, waits for the shell and clicks into the grid.</summary>
    public async Task Open(string ready = "ready")
    {
        Draw();
        Frame.Workbench.ShowPanel(Panel);
        Draw(2);
        await Shows(ready);
        ClickCell(5, 5);
        Draw(2);
    }

    public LayoutNode? Find(string id) =>
        WorkbenchFrame.Descendants(Frame.Gui.RootNode!).FirstOrDefault(node => node.Id == id);

    /// <summary>The middle of a cell of the grid.</summary>
    public Vector2 Cell(int column, int row) => View.View.Origin
        + new Vector2((column + 0.5f) * View.View.Metrics.CellWidth, (row + 0.5f) * View.View.Metrics.RowHeight);

    public void MoveTo(Vector2 position) => Input.MousePosition.Returns(position);

    public void Hold(GMouseButton button, bool down, bool pressed = false)
    {
        Input.IsMouseButtonPressed(button).Returns(pressed);
        Input.IsMouseButtonDown(button).Returns(down);
        Input.IsMouseButtonUp(button).Returns(!down);
    }

    public void Click(Vector2 position, GMouseButton button = GMouseButton.Left)
    {
        MoveTo(position);
        Draw();
        Hold(button, true, true);
        Draw();
        Hold(button, false);
        Draw(2);
    }

    public void ClickCell(int column, int row, GMouseButton button = GMouseButton.Left) =>
        Click(Cell(column, row), button);

    public void Click(string id)
    {
        Draw(2);
        Click(Find(id)!.Rect.Center);
    }

    public void Wheel(float delta)
    {
        Input.MouseWheelDelta.Returns(delta);
        Draw();
        Input.MouseWheelDelta.Returns(0f);
        Draw(2);
    }

    public void Type(string text)
    {
        Input.GetTypedCharacters().Returns(text);
        Draw();
        Input.GetTypedCharacters().Returns("");
        Draw();
    }

    /// <summary>Presses a key for one frame with the modifiers held.</summary>
    public void Press(KeyboardKey key, params KeyboardKey[] held)
    {
        foreach (var modifier in held)
        {
            Input.IsKeyDown(modifier).Returns(true);
        }

        Input.IsKeyPressed(key).Returns(true);
        Draw();
        Input.IsKeyPressed(key).Returns(false);
        foreach (var modifier in held)
        {
            Input.IsKeyDown(modifier).Returns(false);
        }

        Draw();
    }
}

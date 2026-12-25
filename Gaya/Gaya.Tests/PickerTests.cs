namespace Gaya.Tests;

/// <summary>
/// The command palette and Go to File: one box with a focused query, a list and the keys that drive it.
/// </summary>
public sealed class PickerTests
{
    const string PaletteQuery = "gaya.shell.palette/query";

    static void Frames(WorkbenchFrame frame, int count = 3)
    {
        for (var index = 0; index < count; index++)
        {
            frame.Draw();
        }
    }

    static void Press(WorkbenchFrame frame, KeyboardKey key)
    {
        frame.Input.IsKeyPressed(key).Returns(true);
        frame.Draw();
        frame.Input.IsKeyPressed(key).Returns(false);
        Frames(frame);
    }

    static WorkbenchFrame Commands(List<string> ran)
    {
        var frame = new WorkbenchFrame();
        foreach (var name in new[] { "Test: Alpha", "Test: Beta" })
        {
            frame.Commands.Register(new CommandDescriptor(name, name, _ => ran.Add(name)));
        }

        frame.Commands.Register(new CommandDescriptor("off", "Test: Aaa", _ => ran.Add("off"), static _ => false));
        frame.Workbench.ToggleCommandPalette();
        Frames(frame);
        return frame;
    }

    static bool IsOpen(WorkbenchFrame frame) =>
        WorkbenchFrame.Descendants(frame.Gui.RootNode!).Any(static node => node.Id == PaletteQuery);

    /// <summary>
    /// The query has the focus, Down and Enter run the next command, and the box is gone when it runs.
    /// </summary>
    [Fact]
    public void ArrowsAndEnterRunACommandAfterTheBoxClosed()
    {
        var ran = new List<string>();
        using var frame = Commands(ran);
        var openWhenRun = true;
        frame.Commands.Register(new CommandDescriptor("Test: Beta", "Test: Beta", _ =>
        {
            openWhenRun = IsOpen(frame);
            ran.Add("Test: Beta");
        }));
        Assert.Equal(PaletteQuery, frame.Gui.Focus.CurrentFocusedId);

        Press(frame, KeyboardKey.Down);
        Press(frame, KeyboardKey.Enter);

        Assert.Equal(["Test: Beta"], ran);
        Assert.False(openWhenRun);
        Assert.False(IsOpen(frame));
        Assert.False(frame.Gui.Focus.IsTextInputFocused);
    }

    /// <summary>A command that cannot run is left out, so Enter runs the first of those that can.</summary>
    [Fact]
    public void UnavailableCommandsAreLeftOut()
    {
        var ran = new List<string>();
        using var frame = Commands(ran);

        Press(frame, KeyboardKey.PageUp);
        Press(frame, KeyboardKey.Enter);

        Assert.Equal(["Test: Alpha"], ran);
    }

    /// <summary>Escape closes the box without running anything, and so does toggling it again.</summary>
    [Fact]
    public void EscapeAndTogglingCloseTheBox()
    {
        var ran = new List<string>();
        using var frame = Commands(ran);
        Assert.True(IsOpen(frame));

        Press(frame, KeyboardKey.Escape);
        Assert.False(IsOpen(frame));

        frame.Workbench.ToggleCommandPalette();
        Frames(frame);
        Assert.True(IsOpen(frame));
        frame.Workbench.ToggleCommandPalette();
        Frames(frame);
        Assert.False(IsOpen(frame));
        Assert.Empty(ran);
    }

    /// <summary>A field that had the focus gets it back when the box closes.</summary>
    [Fact]
    public void ClosingGivesFocusBack()
    {
        var text = string.Empty;
        using var frame = new WorkbenchFrame(configure: app => app.Panels.Register(new PanelDescriptor("field", "Field",
            PanelPlacement.Center, _ =>
            {
                var panel = Substitute.For<IPanel>();
                panel.When(static p => p.Render(Arg.Any<Gui>())).Do(call =>
                    call.Arg<Gui>().TextInput(ref text, grabFocus: false, id: "field/text"));
                return panel;
            })));
        Frames(frame);
        frame.Gui.Focus.RequestFocus("field/text");
        Frames(frame);
        Assert.Equal("field/text", frame.Gui.Focus.CurrentFocusedId);

        frame.Workbench.ToggleCommandPalette();
        Frames(frame);
        Assert.Equal(PaletteQuery, frame.Gui.Focus.CurrentFocusedId);
        Press(frame, KeyboardKey.Escape);

        Assert.Equal("field/text", frame.Gui.Focus.CurrentFocusedId);
    }

    /// <summary>The palette and Go to File never show together: the one asked for last replaces the other.</summary>
    [Fact]
    public void OnlyOneBoxShowsAtATime()
    {
        var workspace = new WorkspaceContext();
        workspace.Set(AppContext.BaseDirectory, new Dictionary<string, string>());
        using var frame = new WorkbenchFrame(register: services => services.AddSingleton<IWorkspaceContext>(workspace)
            .AddSingleton(static provider => new GoToFile(provider, NullLogger.Instance)));
        var files = frame.Services.GetRequiredService<GoToFile>();
        frame.Workbench.ToggleCommandPalette();
        Frames(frame);
        Assert.True(IsOpen(frame));

        files.Open();
        Frames(frame);
        Assert.True(files.IsOpen);
        Assert.False(IsOpen(frame));

        frame.Workbench.ToggleCommandPalette();
        Frames(frame);
        Assert.False(files.IsOpen);
        Assert.True(IsOpen(frame));
    }

    /// <summary>
    /// The palette's binding works from a text field and a terminal; Go to File's stays out of the terminal.
    /// </summary>
    [Fact]
    public void BindingsReachTheRightInputs()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        var bindings = app.Shortcuts.Entries
            .ToDictionary(static entry => entry.CommandId, static entry => entry.Default);

        Assert.True(bindings[ShellCommands.CommandPalette] is { WorksInTextInput: true, WorksInRawInput: true });
        Assert.True(bindings[ShellCommands.GoToFile] is { WorksInTextInput: true, WorksInRawInput: false });
        Assert.Contains(app.Menus.ItemsFor(MenuIds.File), static item => item.CommandId == ShellCommands.GoToFile);
        Assert.False(app.Commands.Find(ShellCommands.GoToFile)!.CanExecute!(app.Services));
    }

    /// <summary>
    /// Go to File lists the workspace, shows open files first and opens the pick at the typed position.
    /// </summary>
    [Fact]
    public async Task GoToFileOpensThePickedFile()
    {
        using var folder = new TaskWorkspaceFolder();
        folder.Write("src/deep/Target.cs", "");
        var open = folder.Write("zz.txt", "");
        var workspace = new WorkspaceContext();
        var opener = Substitute.For<ISourceOpener>();
        var notifications = Substitute.For<INotifications>();
        var openFiles = Substitute.For<IOpenFiles>();
        openFiles.Files.Returns([open]);
        using var services = new ServiceCollection().AddSingleton<IWorkspaceContext>(workspace)
            .AddSingleton(opener).AddSingleton(notifications).AddSingleton(openFiles).BuildServiceProvider();
        using var picker = new GoToFile(services, NullLogger.Instance);
        workspace.Set(folder.Root, new Dictionary<string, string>());
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(900, 600));
        var font = Font.FromFamilyName("sans-serif", 14);
        void Frame() => WorkbenchFrame.Render(gui, surface, font, picker.Render);
        void Enter()
        {
            input.IsKeyPressed(KeyboardKey.Enter).Returns(true);
            Frame();
            input.IsKeyPressed(KeyboardKey.Enter).Returns(false);
            Frame();
            Frame();
            Frame();
        }

        async Task Shown(string name)
        {
            await TaskTestProcesses.Until(() =>
            {
                Frame();
                return Rows().Any(row => row.Label == name);
            });
        }

        IReadOnlyList<TreeItem> Rows() => (IReadOnlyList<TreeItem>)typeof(GoToFile)
            .GetField("rows", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(picker)!;

        picker.Open();
        await Shown("Target.cs");
        Assert.Equal(["zz.txt", "Target.cs"], Rows().Select(static row => row.Label));
        Assert.Equal("src/deep", Rows()[1].Detail);
        Frame();
        Enter();
        await opener.Received(1).OpenAsync(open, 0, 0, Arg.Any<CancellationToken>());
        notifications.Received(1).Show(Arg.Is<string>(static text => text.Contains("zz.txt")), StatusKind.Error);

        picker.Open();
        await Shown("Target.cs");
        var box = typeof(GoToFile).GetField("box", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(picker)!;
        box.GetType().GetField("query", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(box, "targ:7:3");
        opener.OpenAsync(Arg.Any<string>(), 7, 3, Arg.Any<CancellationToken>()).Returns(true);
        Frame();
        Frame();
        Enter();
        await opener.Received(1).OpenAsync(Path.Combine(folder.Root, "src", "deep", "Target.cs"), 7, 3,
            Arg.Any<CancellationToken>());
        notifications.Received(1).Show(Arg.Any<string>(), Arg.Any<StatusKind>());
    }
}

namespace Gaya.Tests;

/// <summary>The host translates menu, palette, progress and failure text once, where it draws it.</summary>
[Collection(SerialTests.Name)]
public sealed class ShellLocalizationRoutingTests
{
    static readonly Dictionary<string, string> Portuguese = new()
    {
        ["Project"] = "Projeto",
        ["Short"] = "Curto",
        ["Project Settings"] = "Configurações do projeto",
        ["Area"] = "Área",
        ["Name"] = "Nome",
        ["Whole: Title"] = "Inteiro",
        ["Opening project"] = "Abrindo projeto",
    };

    /// <summary>Menu labels and submenu names are translated, and a dynamic label is drawn exactly as its plugin made it.</summary>
    [Fact]
    public void MenuRowsAndSubmenusAreTranslatedButADynamicLabelIsNot()
    {
        var shell = new RecordingShell(Portuguese);
        using var frame = new WorkbenchFrame(localization: shell);
        frame.Commands.Register(new CommandDescriptor("plain", "Area: Plain", static _ => { }) { MenuLabel = "Short" });
        frame.Commands.Register(new CommandDescriptor("dynamic", "Area: Dynamic", static _ => { })
        { MenuLabel = "Ignored", DynamicLabel = static _ => "Dynamic" });
        frame.Menus.Add(new MenuItemDescriptor(MenuIds.Project, "plain", "0-first"));
        frame.Menus.Add(new MenuItemDescriptor(MenuIds.Project, "dynamic", "1-second", Path: "Project Settings"));

        var rows = new List<ControlSemantics>();
        var sink = Substitute.For<IControlSemanticsSink>();
        sink.When(s => s.Publish(Arg.Any<ControlSemantics>())).Do(call => rows.Add(call.Arg<ControlSemantics>()));
        frame.Gui.ControlSemantics = sink;

        frame.Draw();
        var menu = WorkbenchFrame.Descendants(frame.Gui.RootNode!).Single(node => node.Id == "menubar");
        frame.Input.MousePosition.Returns(menu.Rect.Position + new Vector2(15, 15));
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        frame.Draw();
        var projectMenu = Assert.Single(rows, row => row.Label == "Projeto" && row.Role == ControlRole.Menu);
        frame.Input.MousePosition.Returns(projectMenu.Bounds.Position + new Vector2(5, 5));
        frame.Draw();
        rows.Clear();
        frame.Draw();

        Assert.Contains(rows, row => row.Label == "Curto");
        var submenu = Assert.Single(rows, row => row.Label == "Configurações do projeto");
        frame.Input.MousePosition.Returns(submenu.Bounds.Position + new Vector2(5, 5));
        rows.Clear();
        frame.Draw();

        Assert.Contains(rows, row => row.Label == "Dynamic");
        Assert.DoesNotContain("Dynamic", shell.Sources);
        Assert.DoesNotContain("Ignored", shell.Sources);
    }

    /// <summary>The labels the host exposes follow the same rules: whole title first, then its area and name apart.</summary>
    [Fact]
    public void CommandLabelsTranslateTheMenuLabelThenTheTitleWholeOrInParts()
    {
        var shell = new RecordingShell(Portuguese);
        using var frame = new WorkbenchFrame(localization: shell);
        frame.Commands.Register(new CommandDescriptor("short", "Area: Name", static _ => { }) { MenuLabel = "Short" });
        frame.Commands.Register(new CommandDescriptor("parts", "Area: Name", static _ => { }));
        frame.Commands.Register(new CommandDescriptor("whole", "Whole: Title", static _ => { }));
        frame.Commands.Register(new CommandDescriptor("dynamic", "Area: Name", static _ => { }) { DynamicLabel = static _ => "Name" });

        Assert.Equal("Curto", frame.Workbench.CommandLabel("short"));
        Assert.Equal("Área: Nome", frame.Workbench.CommandLabel("parts"));
        Assert.Equal("Inteiro", frame.Workbench.CommandLabel("whole"));
        Assert.Equal("Name", frame.Workbench.CommandLabel("dynamic"));
        // Only the title of "parts" asked for its name: the dynamic label was left alone.
        Assert.Single(shell.Sources, static source => source == "Name");
    }

    /// <summary>Without a shell language service every label stays as its plugin authored it.</summary>
    [Fact]
    public void WithoutAShellLanguageLabelsStayAuthored()
    {
        using var frame = new WorkbenchFrame();
        frame.Commands.Register(new CommandDescriptor("parts", "Area: Name", static _ => { }));

        Assert.Equal("Area: Name", frame.Workbench.CommandLabel("parts"));
    }

    /// <summary>The command palette asks for its heading and for every command title.</summary>
    [Fact]
    public void CommandPaletteRowsAreTranslated()
    {
        var shell = new RecordingShell(Portuguese);
        using var frame = new WorkbenchFrame(localization: shell);
        frame.Commands.Register(new CommandDescriptor("parts", "Area: Name", static _ => { }));
        frame.Commands.Register(new CommandDescriptor("whole", "Whole: Title", static _ => { }));

        frame.Workbench.ToggleCommandPalette();
        frame.Draw();

        Assert.Contains("Command Palette", shell.Sources);
        Assert.Contains("Area: Name", shell.Sources);
        Assert.Contains("Area", shell.Sources);
        Assert.Contains("Whole: Title", shell.Sources);
        Assert.DoesNotContain("Whole", shell.Sources);
    }

    /// <summary>The blocking progress card translates the task's title.</summary>
    [Fact]
    public void ProgressTitleIsTranslated()
    {
        var shell = new RecordingShell(Portuguese);
        using var frame = new WorkbenchFrame(localization: shell);
        frame.Blocker.IsBlocked.Returns(true);
        frame.Blocker.Progress.Returns(new UiBlockerProgress("Opening project"));

        frame.Draw();

        Assert.Contains("Opening project", shell.Sources);
    }

    /// <summary>A panel that fails to load says so through the language service.</summary>
    [Fact]
    public void PanelLoadFailureMessageIsTranslated()
    {
        var shell = new RecordingShell();
        using var frame = new WorkbenchFrame(localization: shell);
        frame.Panels.Register(new PanelDescriptor("broken", "Broken", PanelPlacement.Center,
            static _ => throw new InvalidOperationException("Cannot be created")));

        frame.Draw();

        Assert.Contains("{0} failed to load — see the log.", shell.Sources);
    }

    /// <summary>A panel that fails while drawing says so through the language service.</summary>
    [Fact]
    public void PanelRenderFailureMessageIsTranslated()
    {
        var shell = new RecordingShell();
        using var frame = new WorkbenchFrame(localization: shell);
        frame.Panels.Register(new PanelDescriptor("throws", "Throws", PanelPlacement.Center, static _ => new ThrowingPanel()));

        frame.Draw();

        Assert.Contains("{0} threw while rendering — see the log.", shell.Sources);
    }

    sealed class ThrowingPanel : IPanel
    {
        /// <inheritdoc />
        public void Render(Gui gui) => throw new InvalidOperationException("Body failed");
    }
}

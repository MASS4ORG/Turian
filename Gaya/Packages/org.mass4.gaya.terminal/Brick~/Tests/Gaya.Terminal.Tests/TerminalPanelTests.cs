using System.Diagnostics;
using System.Text;
using static Gaya.Terminal.Tests.PanelHarness;
using GMouseButton = Guinevere.MouseButton;

namespace Gaya.Terminal.Tests;

/// <summary>Tabs, lifetime, sizing, links and registration of the terminals.</summary>
[Collection(SerialTests.Name)]
public sealed class TerminalPanelTests
{
    static bool Alive(int process) => Process.GetProcesses().Any(found => found.Id == process);

    /// <summary>The brick registers its panel, commands, shortcut, settings and service.</summary>
    [Fact]
    public void TheBrickRegistersTheTerminal()
    {
        using var application = PluginHost.Load([typeof(TerminalPlugin).Assembly], NullLogger.Instance);
        var panel = Assert.Single(application.Panels.All, static found => found.Id == TerminalService.PanelId);
        Assert.Equal((PanelPlacement.Bottom, false), (panel.DefaultPlacement, panel.OpenByDefault));
        Assert.NotNull(panel.Factory(application.Services));

        string[] commands = ["new", "toggle", "clear", "close"];
        Assert.All(commands, name => Assert.NotNull(application.Commands.Find("gaya.terminal." + name)));
        Assert.Empty(application.Shortcuts.Conflicts);
        Assert.Contains(application.Settings.Pages, static page => page.Id == TerminalSettings.PageId);
        Assert.Same(application.Services.GetService<TerminalService>(), application.Services.GetService<ITerminals>());

        var plugin = new TerminalPlugin();
        plugin.Start(application.Services);
        var editor = application.Services.GetRequiredService<ISettingsFieldEditors>()
            .Find(TerminalSettings.PageId, nameof(TerminalSettings.DefaultShell));
        DrawEditor(Assert.IsType<ShellFieldEditor>(editor), new TerminalSettings());
        var shortcuts = application.Services.GetRequiredService<IShortcutService>();
        Assert.Equal(TerminalView.Id, shortcuts.RawKeyboardFocus);
        Assert.Contains(shortcuts.Entries, static entry => entry.CommandId == "gaya.terminal.toggle"
            && entry.Default.WorksInRawInput);

        var service = application.Services.GetRequiredService<TerminalService>();
        Assert.False(application.Commands.Find("gaya.terminal.clear")!.CanExecute!(application.Services));
        service.Focused = true;
        plugin.Tick(application.Services, 0f);
        Assert.False(service.Focused);
        plugin.Stop(application.Services);
        service.Open();
        Assert.Empty(service.Tabs);
    }

    /// <summary>The default shell is picked from the shells found.</summary>
    [Fact]
    public void TheDefaultShellIsPickedFromTheShellsFound()
    {
        var settings = new TerminalSettings { DefaultShell = "zsh" };
        var editor = new ShellFieldEditor(static () => [new TerminalShell("zsh", "zsh",
            new ProcessLaunch("/bin/zsh", [], null, null))], static text => text);
        var (written, nodes) = DrawEditor(editor, settings);

        Assert.Equal(1f, editor.Rows);
        Assert.Empty(written);
        Assert.Contains(nodes, static node => node.Id == "field/shell/button");
    }

    static (List<object?> Written, List<LayoutNode> Nodes) DrawEditor(ShellFieldEditor editor,
        TerminalSettings settings)
    {
        var written = new List<object?>();
        var field = new SettingsFieldContext(new SettingsPageDescriptor(settings),
            nameof(TerminalSettings.DefaultShell), "field", () => settings.DefaultShell, written.Add);
        var gui = new Gui { Input = Substitute.For<IInputHandler>() };
        using var surface = SKSurface.Create(new SKImageInfo(400, 100));
        var font = Font.FromFamilyName("sans-serif", 14);
        WorkbenchFrame.Render(gui, surface, font, built => editor.Draw(built, field));
        return (written, [.. WorkbenchFrame.Descendants(gui.RootNode!)]);
    }

    /// <summary>Tabs open from the toolbar and the menu of shells, and close by exiting or by hand.</summary>
    [Fact]
    public async Task TabsOpenAndClose()
    {
        using var terminal = new PanelHarness("printf ready; read line; exit $line");
        await terminal.Open();
        var first = terminal.Service.Active!;
        Assert.Equal("sh", first.Title);

        terminal.Click($"{Panel}/new");
        Assert.Equal(2, terminal.Service.Tabs.Count);
        terminal.Click($"{Panel}/shells");
        terminal.Click($"/menubar/{Panel}/shellMenu/v0/i1");
        Assert.Equal(["sh", "sh", "other"], terminal.Service.Tabs.Select(static tab => tab.Title));
        await terminal.Shows("ready");
        Assert.True(terminal.Frame.Gui.HasFocus(TerminalView.Id), terminal.Frame.Gui.Focus.CurrentFocusedId);
        terminal.Type("typed");
        await terminal.Shows("typed");

        terminal.Service.Select(first.Key);
        terminal.Draw(2);
        first.Session.SendText("0\n");
        await Eventually.Until(() =>
        {
            terminal.Draw();
            return !terminal.Service.Tabs.Contains(first);
        });

        var failing = terminal.Service.Active!;
        failing.Session.SendText("3\n");
        await Eventually.Until(() => !failing.Session.IsRunning);
        terminal.Draw(3);
        Assert.Contains(failing, terminal.Service.Tabs);
        Assert.NotNull(terminal.Find($"{Panel}/status"));

        var process = terminal.Service.Tabs[^1].Session.ProcessId;
        terminal.Service.Close(terminal.Service.Tabs[^1]);
        terminal.Service.Close(failing);
        terminal.Draw(3);
        Assert.Empty(terminal.Service.Tabs);
        terminal.Service.Dispose();
        Assert.False(Alive(process));
    }

    /// <summary>The toolbar clears the shown terminal, and a title the program sets names the tab.</summary>
    [Fact]
    public async Task TheToolbarClears()
    {
        using var terminal = new PanelHarness("printf '\\033]0;named\\007one\\r\\ntwo\\r\\nready'; exec sleep 30");
        await terminal.Open();
        Assert.Equal("named", terminal.Service.Active!.Title);

        terminal.Click($"{Panel}/clear");
        Assert.Equal("ready", terminal.Text);
    }

    /// <summary>Each project has its own tabs, which keep running while another project is open.</summary>
    [Fact]
    public async Task TabsBelongToTheirProject()
    {
        using var terminal = new PanelHarness("pwd; printf ready; exec sleep 30");
        using var one = new TemporaryFolder();
        using var two = new TemporaryFolder();
        terminal.Workspace.Set(one.Path, new Dictionary<string, string>());
        await terminal.Open();
        var first = Assert.Single(terminal.Service.Tabs);

        terminal.Workspace.Set(two.Path, new Dictionary<string, string>());
        terminal.Draw(3);
        var second = Assert.Single(terminal.Service.Tabs);
        Assert.NotSame(first, second);
        Assert.Same(second, terminal.Service.Active);
        await terminal.Shows(Path.GetFileName(two.Path));

        terminal.Workspace.Set(one.Path, new Dictionary<string, string>());
        terminal.Draw(3);
        Assert.Same(first, Assert.Single(terminal.Service.Tabs));
        Assert.Same(first, terminal.Service.Active);
        Assert.True(first.Session.IsRunning && second.Session.IsRunning);

        terminal.Service.Open(folder: two.Path);
        await terminal.Shows(Path.GetFileName(two.Path));
        Assert.Equal(2, terminal.Service.Tabs.Count);
    }

    /// <summary>A terminal opened through the service runs in the open folder and stays after it ends.</summary>
    [Fact]
    public async Task ALaunchStaysAfterItEnds()
    {
        using var terminal = new PanelHarness();
        using var folder = new TemporaryFolder();
        terminal.Workspace.Set(folder.Path, new Dictionary<string, string>());
        ITerminals terminals = terminal.Service;
        terminal.Draw();

        terminals.Open(new ProcessLaunch("/bin/sh", ["-c", "pwd"], null, null), "sign in");
        terminal.Draw(2);
        await Eventually.Until(() => !terminal.Session.IsRunning);
        terminal.Draw(3);

        Assert.Single(terminal.Service.Tabs);
        Assert.Equal(("sign in", 0), (terminal.Service.Active!.Title, terminal.Session.ExitCode));
        await terminal.Shows(Path.GetFileName(folder.Path));

        terminals.Open();
        Assert.Equal(2, terminal.Service.Tabs.Count);
        terminals.Open(new ProcessLaunch("/does/not/exist", [], null, null));
        terminal.Shells = [];
        var none = new TerminalService(terminal.Settings, NullLogger.Instance, notifications: terminal.Notifications,
            findShells: static () => []);
        none.Open();
        Assert.Equal(2, terminal.Service.Tabs.Count);
        terminal.Notifications.Received(2).Show(Arg.Any<string>(), StatusKind.Error);
    }

    /// <summary>Toggling hides the panel only while the terminal has the keyboard.</summary>
    [Fact]
    public async Task ToggleShowsThenHides()
    {
        using var terminal = new PanelHarness();
        terminal.Draw();
        terminal.Service.Toggle();
        terminal.Draw(3);
        await terminal.Shows("ready");
        terminal.Draw(2);
        Assert.True(terminal.Frame.Gui.HasFocus(TerminalView.Id));

        terminal.Service.Toggle();
        terminal.Draw(3);
        Assert.Null(terminal.Find(TerminalView.Id));
        Assert.True(terminal.Session.IsRunning);
    }

    /// <summary>The grid follows the panel and the font, and no program outlives the service.</summary>
    [Fact]
    public async Task TheGridFollowsThePanelAndNoProgramSurvives()
    {
        using var terminal = new PanelHarness("trap 'stty size' WINCH; stty size; printf ready; "
            + "while :; do sleep 0.05; done");
        await terminal.Open();
        var (columns, rows) = terminal.Service.Size;
        await terminal.Shows($"{rows} {columns}");

        terminal.Settings.FontSize = 20f;
        terminal.Draw(3);
        var smaller = terminal.Service.Size;
        Assert.True(smaller.Columns < columns && smaller.Rows < rows);
        await terminal.Shows($"{smaller.Rows} {smaller.Columns}");
        terminal.Frame.Themes.SetScale(ThemeTokens.Default.FontSize, 1.5f);
        terminal.Draw(3);

        terminal.Click($"{Panel}/new");
        var processes = terminal.Service.Tabs.Select(static tab => tab.Session.ProcessId).ToArray();
        Assert.All(processes, static process => Assert.True(Alive(process)));
        terminal.Service.Dispose();
        Assert.All(processes, static process => Assert.False(Alive(process)));
    }

    /// <summary>Box lines and blocks fill their cells, so lines have no gap between rows.</summary>
    [Fact]
    public async Task BoxLinesJoinAcrossRows()
    {
        using var terminal = new PanelHarness("printf '│\\r\\n│\\r\\n┏╋╯▀▄▊▐\\r\\nready'; exec sleep 30");
        using var folder = new TemporaryFolder();
        await terminal.Open();
        var shot = Path.Combine(folder.Path, "boxes.png");
        terminal.Frame.Capture(shot);
        using var image = SKBitmap.Decode(shot);
        var cell = terminal.View.View.Metrics;
        var origin = terminal.View.View.Origin;
        var background = image.GetPixel((int)(origin.X + 3 * cell.CellWidth), (int)origin.Y + 1);

        for (var y = (int)MathF.Ceiling(origin.Y); y < (int)(origin.Y + 2 * cell.RowHeight); y++)
        {
            var row = Enumerable.Range((int)origin.X, (int)cell.CellWidth).Select(x => image.GetPixel(x, y));
            Assert.Contains(row, pixel => pixel != background);
        }
    }

    /// <summary>Every cursor shape is drawn over wide, styled and combined characters, blinking or not.</summary>
    [Fact]
    public async Task CursorShapesAndTextStylesAreDrawn()
    {
        using var terminal = new PanelHarness("printf ready; exec sleep 30");
        terminal.Settings.CursorBlink = true;
        await terminal.Open();
        var accents = new string('\u0301', 40);
        void Show(string output)
        {
            terminal.Session.Screen.Write(Encoding.UTF8.GetBytes(output));
            terminal.Service.Active!.Dirty = true;
            terminal.Draw(2);
        }

        // Home, then a wide character with the cursor on its second half.
        Show($"\u001b[2J\u001b[H\u001b[1;3;4;9mbold\u001b[0m\r\ne{accents}\r\nab中\b");
        Assert.Contains($"e{accents}", terminal.Text, StringComparison.Ordinal);
        foreach (var style in (string[])["\u001b[2 q", "\u001b[4 q", "\u001b[6 q", "\b\b\b", "\u001b[2 q",
            "\u001b[30G"])
        {
            Show(style);
        }

        // Past the blink period the cursor is hidden for half of it.
        terminal.Frame.Gui.Time.Update(0.6);
        terminal.Draw(2);
        terminal.Frame.Gui.Focus.ClearFocus();
        terminal.Draw(2);
        Assert.False(terminal.Frame.Gui.HasFocus(TerminalView.Id));
    }

    /// <summary>A named link may only point at a web address or at something on this computer.</summary>
    [Fact]
    public void NamedLinksAreRestricted()
    {
        using var folder = new TemporaryFolder();
        var file = Path.Combine(folder.Path, "a b.txt");
        File.WriteAllText(file, "");

        Assert.Equal("https://example.com/x", TerminalLinks.Safe("https://example.com/x"));
        Assert.Equal(file, TerminalLinks.Safe(new Uri(file).AbsoluteUri));
        // A drive path has no leading slash of its own.
        var local = new Uri(file).AbsolutePath.TrimStart('/');
        Assert.Equal(file, TerminalLinks.Safe($"file://{Environment.MachineName}/{local}"));
        Assert.Null(TerminalLinks.Safe("file://elsewhere/etc/passwd"));
        Assert.Null(TerminalLinks.Safe("file:////server/share/x"));
        Assert.Null(TerminalLinks.Safe("file:///does/not/exist"));
        Assert.Null(TerminalLinks.Safe("javascript:alert(1)"));
        Assert.Null(TerminalLinks.Safe("vscode://open?x"));
        Assert.Null(TerminalLinks.Safe("not a uri"));
    }

    /// <summary>Control click opens what the row shows or names, the way the Tasks panel does.</summary>
    [Fact]
    public async Task LinksAreOpenedWithControlClick()
    {
        using var folder = new TemporaryFolder();
        var file = Path.Combine(folder.Path, "code.cs");
        File.WriteAllText(file, "");
        const string named = "\\033]8;;https://named.example/\\007click\\033]8;;\\007";
        using var terminal = new PanelHarness(
            $"printf 'code.cs:3:4\\r\\n世 https://refused.example\\r\\n{named}\\r\\n"
            + "\\033]8;;ftp://no\\007no\\033]8;;\\007\\r\\nready'; exec sleep 30");
        terminal.Workspace.Set(folder.Path, new Dictionary<string, string>());
        terminal.Opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(false));
        await terminal.Open();

        // Command on macOS, Control elsewhere: the modifier that follows a link.
        var follow = OperatingSystem.IsMacOS() ? KeyboardKey.LeftSuper : KeyboardKey.LeftControl;
        terminal.Input.IsKeyDown(follow).Returns(true);
        terminal.ClickCell(2, 0);
        terminal.ClickCell(5, 1);
        terminal.ClickCell(1, 2);
        terminal.ClickCell(0, 3);
        terminal.Input.IsKeyDown(follow).Returns(false);
        terminal.Draw(2);

        _ = terminal.Opener.Received(1).OpenAsync(file, 3, 4, Arg.Any<CancellationToken>());
        Assert.Equal(["https://refused.example", "https://named.example/"], terminal.External);
        terminal.Notifications.Received(2).Show(Arg.Any<string>(), StatusKind.Error);

        // The context menu offers the link under the pointer.
        terminal.ClickCell(1, 2, GMouseButton.Right);
        terminal.Click($"/menubar/{Panel}/view/menu/v0/i4");
        Assert.Equal("https://named.example/", terminal.External[^1]);
    }

    sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("gaya-terminal-").FullName;

        public void Dispose() => Directory.Delete(Path, true);
    }
}

using System.Numerics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Dap.Tests;

/// <summary>The debugger's panels draw what the controller holds and send the user's clicks back to it.</summary>
public sealed class DebugPanelTests : IAsyncDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("gaya-debug-panels-").FullName;
    readonly ControllerRig rig = new();
    readonly HeadlessGui gui = new();

    string Source => Path.Combine(folder, "Program.cs");

    public async ValueTask DisposeAsync()
    {
        gui.Dispose();
        await rig.DisposeAsync();
        Directory.Delete(folder, true);
    }

    void Frames(IPanel panel, int count = 2)
    {
        for (var i = 0; i < count; i++)
        {
            gui.Frame(panel.Render);
        }
    }

    void ClickRow(IPanel panel, int row)
    {
        var rect = gui.Find($"treeview/row{row}")!.Rect;
        gui.Input.MoveTo(new Vector2(rect.X + rect.W / 2f, rect.Y + rect.H / 2f));
        gui.Frame(panel.Render);
        gui.Input.Press(MouseButton.Left);
        gui.Frame(panel.Render);
        gui.Input.Release(MouseButton.Left);
        gui.Frame(panel.Render);
    }

    async Task StopAsync()
    {
        File.WriteAllText(Source, "line\n");
        await rig.StopAtAsync(Source);
    }

    [Fact]
    public void BeforeAStopTheStackAndTheVariablesAreEmpty()
    {
        var stack = new CallStackPanel(rig.Controller);
        var variables = new VariablesPanel(rig.Controller);

        Frames(stack);
        Assert.Null(gui.Find("gaya.debug.callStack/tree"));
        Frames(variables);
        Assert.Null(gui.Find("gaya.debug.variables/tree"));
    }

    [Fact]
    public async Task TheCallStackListsTheThreadsAndFramesAndAClickSelectsAFrame()
    {
        await StopAsync();
        var panel = new CallStackPanel(rig.Controller);

        Frames(panel, 3);
        Assert.NotNull(gui.Find("gaya.debug.callStack/tree"));
        Assert.NotNull(gui.Find("treeview/row2"));
        ClickRow(panel, 2);

        Assert.Equal("Run", rig.Controller.SelectedFrame!.Name);
        Assert.Equal("Main   Program.cs:12", CallStackPanel.Label(rig.Controller.Threads[0].Frames![0]));
        Assert.Equal("Run", CallStackPanel.Label(rig.Controller.Threads[0].Frames![1]));
    }

    [Fact]
    public async Task TheVariablesPanelOpensTheLocalsAndReadsTheirChildren()
    {
        await StopAsync();
        var panel = new VariablesPanel(rig.Controller);

        Frames(panel, 3);
        await ControllerRig.Until(() => rig.Controller.Scopes[0].Children is not null);
        Frames(panel, 3);

        Assert.NotNull(gui.Find("gaya.debug.variables/tree"));
        Assert.NotNull(gui.Find("treeview/row1"));
        Assert.Equal(3, Enumerable.Range(0, 3).Count(row => gui.Find($"treeview/row{row}") is not null));
        Assert.Single(rig.Adapter.RequestsOf("variables"));
        Assert.Equal("x = 1   [int]", DebugRows.Label(rig.Controller.Scopes[0].Children![0]));
    }

    [Fact]
    public async Task AWatchShowsItsValueAndAnErrorAndCanBeRemoved()
    {
        await StopAsync();
        rig.Controller.AddWatch("x");
        await ControllerRig.Until(() => rig.Controller.Watches[0].Value is not null);
        var panel = new WatchPanel(rig.Controller);

        Frames(panel, 3);
        Assert.NotNull(gui.Find("treeview/row0"));
        Assert.Equal("x = <x>", WatchPanel.Label(rig.Controller.Watches[0]));

        rig.Controller.RemoveWatch(rig.Controller.Watches[0]);
        Frames(panel, 3);
        Assert.Null(gui.Find("gaya.debug.watch/tree"));
        Assert.Equal("y: bad", WatchPanel.Label(new WatchEntry("y") { Error = "bad" }));
        Assert.Equal("z", WatchPanel.Label(new WatchEntry("z")));
    }

    [Fact]
    public void TheBreakpointsPanelListsBreakpointsWithWhatTheyWaitForAndExceptionFilters()
    {
        var panel = new BreakpointsPanel(rig.Controller, null, NullLogger.Instance);
        Frames(panel);
        Assert.Null(gui.Find("gaya.debug.breakpoints/tree"));

        var one = rig.Controller.Breakpoints.Add(Source, 4, condition: "x > 1");
        rig.Controller.Breakpoints.Add(Source, 6, enabled: false);
        rig.Controller.ExceptionFilters.Offer([new DapExceptionBreakpointsFilter("all", "All exceptions")]);
        Frames(panel, 3);

        Assert.NotNull(gui.Find("gaya.debug.breakpoints/tree"));
        Assert.NotNull(gui.Find("gaya.debug.breakpoints/filters"));
        Assert.NotNull(gui.Find("treeview/row1"));
        Assert.Equal("Program.cs:4   when x > 1", BreakpointsPanel.Label(one, sessionActive: false));
        Assert.Equal("Program.cs:4   when x > 1   (not verified)", BreakpointsPanel.Label(one, sessionActive: true));
        Assert.EndsWith("(not verified: no code)", BreakpointsPanel.Label(one with { Message = "no code" }, true), StringComparison.Ordinal);
        Assert.Equal("Program.cs:4   hit count 3   logs hi",
            BreakpointsPanel.Label(one with { Condition = null, HitCondition = "3", LogMessage = "hi" }, false));
    }

    [Fact]
    public void AClickOnABreakpointOpensItsLine()
    {
        var panel = new BreakpointsPanel(rig.Controller, rig.Opener, NullLogger.Instance);
        rig.Controller.Breakpoints.Add(Source, 4);
        Frames(panel, 3);

        ClickRow(panel, 0);

        rig.Opener.Received().OpenAsync(Source, 4, Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheConsoleFollowsWhatIsWrittenToIt()
    {
        await rig.StartAsync();
        await rig.Adapter.SendEventAsync("output", """{"category":"stdout","output":"hello\n"}""");
        await ControllerRig.Until(() => rig.Controller.Console.Any(static line => line.Text == "hello"));
        var panel = new DebugConsolePanel(rig.Controller);

        Frames(panel, 3);

        Assert.NotNull(gui.Find("gaya.debug.console/input"));
        Assert.NotNull(gui.Find("gaya.debug.console/line0"));
        Assert.Equal(DebugConsolePanel.ColorOf("stdout"), DebugConsolePanel.ColorOf("console"));
        Assert.NotEqual(DebugConsolePanel.ColorOf("stdout"), DebugConsolePanel.ColorOf("stderr"));
        Assert.Equal(DebugConsolePanel.ColorOf("error"), DebugConsolePanel.ColorOf("stderr"));
    }

    [Fact]
    public async Task RunAndDebugOffersToKeepASuggestedConfigurationAndToStartIt()
    {
        rig.Definition.Fixed.Add(new DebugConfigurationTemplate("Suggested", "launch", new JsonObject { ["program"] = "app.dll" }));
        await rig.Configurations.RefreshAsync();
        var panel = new RunDebugPanel(rig.Controller);

        Frames(panel);
        Assert.NotNull(gui.Find("gaya.debug.run/suggested"));
        gui.Click(panel.Render, "gaya.debug.run/keep");
        Frames(panel);
        Assert.Single(rig.Settings.Configurations);
        Assert.Null(gui.Find("gaya.debug.run/suggested"));
        Assert.NotNull(gui.Find("gaya.debug.run/Name"));
        Assert.NotNull(gui.Find("gaya.debug.run/Program"));
        Assert.NotNull(gui.Find("gaya.debug.run/stopAtEntry"));

        gui.Click(panel.Render, "gaya.debug.run/start");
        await ControllerRig.Until(() => rig.Controller.Phase == DebugPhase.Running);
        Assert.Single(rig.Adapter.RequestsOf("launch"));
        Frames(panel);
        Assert.NotNull(gui.Find("gaya.debug.run/status"));
    }

    [Fact]
    public void WithoutAConfigurationThePanelOffersToAddOne()
    {
        var panel = new RunDebugPanel(rig.Controller);

        Frames(panel);
        gui.Click(panel.Render, "gaya.debug.run/add");

        Assert.Equal("New configuration", Assert.Single(rig.Settings.Configurations).Name);
        Assert.Equal("fake", rig.Settings.Configurations[0].Type);
    }

    [Fact]
    public async Task TheToolbarStepsAndStopsAStoppedProgram()
    {
        await StopAsync();
        var panel = new RunDebugPanel(rig.Controller);
        Frames(panel);

        gui.Click(panel.Render, "gaya.debug.run/over");
        await ControllerRig.Until(() => rig.Adapter.RequestsOf("next").Count == 1);
        await rig.Adapter.SendEventAsync("stopped", """{"reason":"step","threadId":1}""");
        await ControllerRig.Until(() => rig.Controller.IsStopped && rig.Controller.StopSummary == "step");
        gui.Click(panel.Render, "gaya.debug.run/stop");
        await ControllerRig.Until(() => rig.Controller.Phase == DebugPhase.Idle);

        Assert.Single(rig.Adapter.RequestsOf("next"));
    }
}

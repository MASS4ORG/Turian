namespace Gaya.TextEditor.Dap.Tests;

/// <summary>What the controller shows once the program stopped: frames, variables, watches, console and the run commands.</summary>
public sealed class DebugControllerStopTests : IDisposable
{
    /// <summary>A continued event for another thread preserves the stopped frame and its variables.</summary>
    [Fact]
    public async Task AnotherThreadsContinuedEventKeepsTheControllerStopped()
    {
        await using var rig = await StoppedAsync();
        var frame = rig.Controller.SelectedFrame;

        await rig.Adapter.SendEventAsync("continued", """{"threadId":2,"allThreadsContinued":false}""");
        await rig.Adapter.SendEventAsync("output", """{"output":"continued marker"}""");
        await ControllerRig.Until(() => rig.Controller.Console.Any(static line => line.Text == "continued marker"));

        Assert.True(rig.Controller.IsStopped);
        Assert.Same(frame, rig.Controller.SelectedFrame);
    }

    readonly string folder = Directory.CreateTempSubdirectory("gaya-debug-").FullName;

    string Source => Path.Combine(folder, "Program.cs");

    public void Dispose() => Directory.Delete(folder, true);

    async Task<ControllerRig> StoppedAsync()
    {
        File.WriteAllText(Source, "line\n");
        var rig = new ControllerRig();
        await rig.StopAtAsync(Source);
        return rig;
    }

    [Fact]
    public async Task AStopSelectsTheInnermostFrameWithAFileAndMarksItsLine()
    {
        await using var rig = await StoppedAsync();
        var controller = rig.Controller;

        Assert.Equal(DebugPhase.Stopped, controller.Phase);
        Assert.True(controller.IsStopped);
        Assert.Equal("Paused: breakpoint", controller.Status);
        Assert.Equal("breakpoint", controller.StopSummary);
        Assert.Equal(1, controller.SelectedThreadId);
        Assert.Equal("Main", controller.SelectedFrame!.Name);
        Assert.Equal(new ExecutionLocation(Source, 12, 5), controller.Execution);
        var thread = Assert.Single(controller.Threads);
        Assert.True(thread.IsCurrent);
        Assert.Equal(["Main", "Run"], thread.Frames!.Select(static frame => frame.Name));
        Assert.Equal(["Locals", "Statics"], controller.Scopes.Select(static scope => scope.Name));
        Assert.True(controller.Scopes[1].IsExpensive);
        Assert.Contains(DebugPanelIds.Variables, PanelsShown(rig));
        Assert.Contains(DebugPanelIds.CallStack, PanelsShown(rig));
    }

    [Fact]
    public async Task TheFileOfTheStopIsOpenedThroughTheSourceOpenerOnUpdate()
    {
        await using var rig = await StoppedAsync();

        rig.Controller.Update();
        rig.Controller.Update();

        await rig.Opener.Received(1).OpenAsync(Source, 12, 5, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AFileTheStudioCannotOpenIsNotOpenedAndAFrameWithoutAFileHasNoLocation()
    {
        File.WriteAllText(Source, "line\n");
        await using var rig = new ControllerRig();
        rig.Opener.CanOpenInStudio(Arg.Any<string>()).Returns(false);
        await rig.StopAtAsync(Source);

        rig.Controller.Update();
        await rig.Opener.DidNotReceive().OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());

        rig.Controller.SelectFrame(1, rig.Controller.Threads[0].Frames![1]);
        Assert.Null(rig.Controller.Execution);
        Assert.Equal("Run", rig.Controller.SelectedFrame!.Name);
    }

    [Fact]
    public async Task SelectingAFrameReadsItsScopesAndMarksItsLine()
    {
        await using var rig = await StoppedAsync();
        rig.Adapter.Reply("stackTrace", $$"""
            {"stackFrames":[{"id":1000,"name":"Main","source":{"path":{{JsonSerializer.Serialize(Source)}}},"line":12,"column":5},
            {"id":1001,"name":"Run","source":{"path":{{JsonSerializer.Serialize(Source)}}},"line":3,"column":1}]}
            """);
        var frame = new DapStackFrame(1001, "Run", new DapSource("Program.cs", Source), 3, 1);

        rig.Controller.SelectFrame(1, frame);
        await ControllerRig.Until(() => rig.Adapter.RequestsOf("scopes").Count == 2);

        Assert.Equal(1001, rig.Adapter.RequestsOf("scopes")[1].Arguments.GetProperty("frameId").GetInt32());
        Assert.Equal(new ExecutionLocation(Source, 3, 1), rig.Controller.Execution);
    }

    [Fact]
    public async Task VariablesAreReadOneLevelAtATimeWhenOpened()
    {
        await using var rig = await StoppedAsync();
        var locals = rig.Controller.Scopes[0];
        Assert.Null(locals.Children);
        Assert.Empty(rig.Adapter.RequestsOf("variables"));

        rig.Controller.LoadChildren(locals);
        rig.Controller.LoadChildren(locals);
        await ControllerRig.Until(() => locals.Children is not null);

        Assert.Single(rig.Adapter.RequestsOf("variables"));
        Assert.Equal(["x", "list"], locals.Children!.Select(static child => child.Name));
        var list = locals.Children![1];
        Assert.True(list.HasChildren);
        Assert.Null(list.Children);
        Assert.Equal("x = 1", locals.Children[0].Label);
        rig.Controller.LoadChildren(list);
        await ControllerRig.Until(() => list.Children is not null);
        Assert.Equal(9, rig.Adapter.RequestsOf("variables")[1].Arguments.GetProperty("variablesReference").GetInt32());
    }

    [Fact]
    public async Task ChildrenThatCannotBeReadReportTheError()
    {
        await using var rig = await StoppedAsync();
        rig.Adapter.On("variables", _ => throw new FakeFailure("The object is gone"));
        var locals = rig.Controller.Scopes[0];

        rig.Controller.LoadChildren(locals);
        await ControllerRig.Until(() => locals.Children is not null);

        Assert.Empty(locals.Children!);
        Assert.Equal("The object is gone", locals.Error);
        Assert.False(locals.IsLoading);
    }

    [Fact]
    public async Task ResumingDropsWhatWasReadAndASlowAnswerIsIgnored()
    {
        await using var rig = await StoppedAsync();
        var locals = rig.Controller.Scopes[0];

        await rig.Controller.ContinueAsync();
        await ControllerRig.Until(() => rig.Controller.Phase == DebugPhase.Running);

        Assert.Empty(rig.Controller.Scopes);
        Assert.Empty(rig.Controller.Threads);
        Assert.Null(rig.Controller.SelectedFrame);
        Assert.Null(rig.Controller.Execution);
        Assert.Equal("Debugging App", rig.Controller.Status);
        rig.Controller.LoadChildren(locals);
        Assert.Empty(rig.Adapter.RequestsOf("variables"));
        Assert.Single(rig.Adapter.RequestsOf("continue"));
    }

    [Fact]
    public async Task TheOtherThreadsAskForTheirFramesWhenOpened()
    {
        File.WriteAllText(Source, "line\n");
        await using var rig = new ControllerRig();
        rig.Adapter.Reply("threads", """{"threads":[{"id":1,"name":"main"},{"id":2,"name":"worker"}]}""");
        await rig.StopAtAsync(Source);
        var other = rig.Controller.Threads.Single(static thread => thread.Id == 2);
        Assert.Null(other.Frames);

        rig.Controller.LoadFrames(2);
        rig.Controller.LoadFrames(2);
        await ControllerRig.Until(() => rig.Controller.Threads.Single(static thread => thread.Id == 2).Frames is { Count: > 0 });

        Assert.Equal(2, rig.Adapter.RequestsOf("stackTrace").Count);
        Assert.Equal(2, rig.Adapter.RequestsOf("stackTrace")[1].Arguments.GetProperty("threadId").GetInt32());
    }

    [Fact]
    public async Task TheRunCommandsSendTheirRequestsToTheStoppedThread()
    {
        await using var rig = await StoppedAsync();

        await rig.Controller.StepOverAsync();
        await ControllerRig.Until(() => rig.Controller.Phase == DebugPhase.Running);
        await rig.Adapter.SendEventAsync("stopped", """{"reason":"step","threadId":1}""");
        await ControllerRig.Until(() => rig.Controller.IsStopped && rig.Controller.Status == "Paused: step");
        await rig.Controller.StepIntoAsync();
        await ControllerRig.Until(() => rig.Controller.Phase == DebugPhase.Running);
        await rig.Adapter.SendEventAsync("stopped", """{"reason":"step","threadId":1}""");
        await ControllerRig.Until(() => rig.Adapter.RequestsOf("stackTrace").Count == 3 && rig.Controller.IsStopped);
        await rig.Controller.StepOutAsync();

        Assert.Single(rig.Adapter.RequestsOf("next"));
        Assert.Single(rig.Adapter.RequestsOf("stepIn"));
        Assert.Single(rig.Adapter.RequestsOf("stepOut"));
        Assert.Equal(1, rig.Adapter.RequestsOf("next")[0].Arguments.GetProperty("threadId").GetInt32());
    }

    [Fact]
    public async Task PausingNeedsARunningProgramAndSteppingNeedsAStoppedOne()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();
        Assert.True(rig.Controller.CanPause);

        await rig.Controller.StepOverAsync();
        await rig.Controller.ContinueAsync();
        await rig.Controller.PauseAsync();

        Assert.Empty(rig.Adapter.RequestsOf("next"));
        Assert.Empty(rig.Adapter.RequestsOf("continue"));
        Assert.Single(rig.Adapter.RequestsOf("pause"));
    }

    [Fact]
    public async Task AStepTheAdapterRefusesIsReportedInTheConsole()
    {
        await using var rig = await StoppedAsync();
        rig.Adapter.On("next", _ => throw new FakeFailure("Cannot step here"));

        await rig.Controller.StepOverAsync();

        Assert.Contains(rig.Controller.Console, line => line.Text == "Cannot step here");
        await ControllerRig.Until(() => rig.Controller.IsStopped);
    }

    [Fact]
    public async Task RunningToALineAddsABreakpointThatGoesAtTheNextStop()
    {
        await using var rig = await StoppedAsync();

        await rig.Controller.RunToLineAsync(Source, 30);

        Assert.Contains(rig.Controller.Breakpoints.All(), static breakpoint => breakpoint.Line == 30);
        await ControllerRig.Until(() => rig.Adapter.RequestsOf("continue").Count == 1);
        await rig.Adapter.SendEventAsync("stopped", """{"reason":"breakpoint","threadId":1}""");
        await ControllerRig.Until(() => rig.Controller.Breakpoints.All().Count == 0);
    }

    [Fact]
    public async Task RunningToALineNeedsAStoppedProgram()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();

        await rig.Controller.RunToLineAsync(Source, 30);

        Assert.Empty(rig.Controller.Breakpoints.All());
    }

    [Fact]
    public async Task WatchesAreEvaluatedAtEveryStopAndKeptWithTheWorkspace()
    {
        await using var rig = await StoppedAsync();

        rig.Controller.AddWatch("x + 1");
        rig.Controller.AddWatch("   ");
        await ControllerRig.Until(() => rig.Controller.Watches.Count == 1 && rig.Controller.Watches[0].Value is not null);

        var watch = rig.Controller.Watches[0];
        Assert.Equal("<x + 1>", watch.Value);
        Assert.Null(watch.Error);
        Assert.Equal(["x + 1"], rig.Settings.Watches);
        Assert.Contains(DebugSettings.PageId, rig.Editor.Notified);
        var evaluated = rig.Adapter.RequestsOf("evaluate").Last().Arguments;
        Assert.Equal("watch", evaluated.GetProperty("context").GetString());
        Assert.Equal(1000, evaluated.GetProperty("frameId").GetInt32());

        rig.Adapter.On("evaluate", _ => throw new FakeFailure("x is not defined"));
        await rig.Controller.RefreshWatchesAsync();
        Assert.Equal("x is not defined", watch.Error);
        Assert.Null(watch.Value);
    }

    [Fact]
    public async Task AWatchWithMembersBecomesANodeAndWatchesCanBeEditedAndRemoved()
    {
        await using var rig = await StoppedAsync();
        rig.Adapter.On("evaluate", _ => Task.FromResult<object?>("""{"result":"List<int>","type":"List","variablesReference":5}"""));
        rig.Controller.AddWatch("list");
        await ControllerRig.Until(() => rig.Controller.Watches.Count == 1 && rig.Controller.Watches[0].Node is not null);
        var watch = rig.Controller.Watches[0];
        Assert.True(watch.Node!.HasChildren);

        rig.Controller.EditWatch(watch, "other");
        Assert.Equal("other", watch.Expression);
        Assert.Equal(["other"], rig.Settings.Watches);

        rig.Controller.EditWatch(watch, "  ");
        Assert.Empty(rig.Controller.Watches);
        Assert.Empty(rig.Settings.Watches);
    }

    [Fact]
    public async Task SavedWatchesAreLoadedByANewController()
    {
        var rig = new ControllerRig();
        await using (rig)
        {
            rig.Settings.Watches = ["a", "b"];
            var controller = new DebugController(rig.Catalog, rig.Workspace, rig.Configurations, new BreakpointStore(),
                new ExceptionFilterSelection(), rig.Settings, null, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

            Assert.Equal(["a", "b"], controller.Watches.Select(static watch => watch.Expression));
        }
    }

    [Fact]
    public async Task TheConsoleEvaluatesInTheSelectedFrameAndWritesInputAndResult()
    {
        await using var rig = await StoppedAsync();

        await rig.Controller.EvaluateInConsoleAsync("x * 2");
        await rig.Controller.EvaluateInConsoleAsync("  ");

        var lines = rig.Controller.Console.TakeLast(2).ToList();
        Assert.Equal(new ConsoleLine("input", "x * 2"), lines[0]);
        Assert.Equal(new ConsoleLine("result", "<x * 2>"), lines[1]);
        var request = rig.Adapter.RequestsOf("evaluate").Last().Arguments;
        Assert.Equal("repl", request.GetProperty("context").GetString());
        Assert.Equal(1000, request.GetProperty("frameId").GetInt32());
    }

    [Fact]
    public async Task TheConsoleReportsAnErrorAndAMissingSession()
    {
        await using var rig = new ControllerRig();
        await rig.Controller.EvaluateInConsoleAsync("1");
        Assert.Equal(new ConsoleLine("error", "Start debugging to evaluate expressions."), rig.Controller.Console[^1]);

        await rig.StartAsync();
        rig.Adapter.On("evaluate", static _ => throw new FakeFailure("Unknown identifier"));
        await rig.Controller.EvaluateInConsoleAsync("nope");
        Assert.Equal(new ConsoleLine("error", "Unknown identifier"), rig.Controller.Console[^1]);
    }

    [Fact]
    public async Task HoverEvaluatesOnlyInAStoppedFrame()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();
        Assert.Null(await rig.Controller.EvaluateForHoverAsync("x", CancellationToken.None));

        File.WriteAllText(Source, "line\n");
        await using var stopped = new ControllerRig();
        await stopped.StopAtAsync(Source);
        var (value, type) = (await stopped.Controller.EvaluateForHoverAsync("x", CancellationToken.None))!.Value;
        Assert.Equal(("<x>", "string"), (value, type));
        stopped.Adapter.On("evaluate", static _ => throw new FakeFailure("no"));
        Assert.Null(await stopped.Controller.EvaluateForHoverAsync("x", CancellationToken.None));
    }

    [Fact]
    public async Task AStopOnAnExceptionIsWrittenToTheConsole()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();

        await rig.Adapter.SendEventAsync("stopped", """{"reason":"exception","threadId":1,"text":"NullReferenceException"}""");

        await ControllerRig.Until(() => rig.Controller.Console.Any(static line => line.Text.Contains("NullReferenceException")));
        Assert.Equal("exception, NullReferenceException", rig.Controller.StopSummary);
    }

    [Theory]
    [InlineData("pause", "paused")]
    [InlineData("step", "step")]
    [InlineData("entry", "entry")]
    [InlineData("data breakpoint", "data breakpoint")]
    public async Task TheStopSummaryNamesTheReason(string reason, string summary)
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();

        await rig.Adapter.SendEventAsync("stopped", $$"""{"reason":"{{reason}}","threadId":1}""");

        await ControllerRig.Until(() => rig.Controller.StopSummary == summary);
    }

    [Fact]
    public async Task BreakpointChangesAndExceptionFiltersRaiseTheChangeEvent()
    {
        await using var rig = new ControllerRig();
        var raised = 0;
        rig.Controller.Changed += () => raised++;

        rig.Controller.ToggleBreakpoint(Source, 4);
        rig.Controller.ExceptionFilters.Offer([new DapExceptionBreakpointsFilter("all", "All", true)]);

        Assert.True(raised >= 2);
        Assert.True(rig.Controller.Version >= 2);
        Assert.Single(rig.Controller.Breakpoints.All());
    }

    static IEnumerable<string> PanelsShown(ControllerRig rig)
    {
        rig.Controller.Update();
        return rig.Shell.ReceivedCalls().Where(static call => call.GetMethodInfo().Name == nameof(IShellHost.ShowPanel))
            .Select(static call => (string)call.GetArguments()[0]!);
    }
}

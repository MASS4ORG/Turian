namespace Gaya.TextEditor.Dap.Tests;

public sealed class RunControlTests
{
    /// <summary>Resuming waits for breakpoint acknowledgements so a newly added run-to-cursor breakpoint takes effect.</summary>
    [Fact]
    public async Task ResumeWaitsForPendingBreakpointUpdates()
    {
        await using var rig = new Rig();
        await rig.StartAndStopAsync();
        var reply = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Adapter.On("setBreakpoints", _ => reply.Task);
        rig.Breakpoints.Add(Rig.Full("source.cs"), 30);

        var resuming = rig.Session.ContinueAsync(cancellation: TestContext.Current.CancellationToken);
        Assert.Empty(rig.Adapter.RequestsOf("continue"));
        reply.SetResult("""{"breakpoints":[{"verified":true,"line":30}]}""");
        await resuming.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);

        Assert.Single(rig.Adapter.RequestsOf("continue"));
    }

    const string Frames = """
        {"stackFrames":[{"id":1000,"name":"Main","source":{"path":"/w/Program.cs"},"line":12,"column":5},
        {"id":1001,"name":"Run","line":3,"column":1}],"totalFrames":40}
        """;

    [Fact]
    public async Task AStopLeadsThroughStackScopesAndVariablesFetchedOnDemand()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Adapter.SendEventAsync(
            "stopped", """{"reason":"breakpoint","description":"Hit breakpoint","threadId":1,"allThreadsStopped":true}""");
        await Rig.Until(() => rig.Session.State == DebugSessionState.Stopped);
        Assert.Equal(1, rig.Session.StoppedThreadId);
        Assert.Equal("breakpoint", rig.Session.StopReason);
        Assert.Equal("Hit breakpoint", rig.Session.StopDescription);
        await Rig.Until(() => rig.Stops.Count == 1);

        rig.Adapter.Reply("stackTrace", Frames);
        var trace = await rig.Session.GetStackTraceAsync(1, 0, 20, TestContext.Current.CancellationToken);
        var sent = rig.Adapter.RequestsOf("stackTrace").Single().Arguments;
        Assert.Equal(1, sent.GetProperty("threadId").GetInt32());
        Assert.Equal(20, sent.GetProperty("levels").GetInt32());
        Assert.Equal(40, trace.TotalFrames);
        Assert.Equal(["Main", "Run"], trace.StackFrames.Select(static frame => frame.Name));
        Assert.Equal("/w/Program.cs", trace.StackFrames[0].Source?.Path);

        rig.Adapter.Reply(
            "scopes",
            """{"scopes":[{"name":"Locals","variablesReference":7},{"name":"Statics","variablesReference":8,"expensive":true}]}""");
        var scopes = await rig.Session.GetScopesAsync(1000, TestContext.Current.CancellationToken);
        Assert.Equal(1000, rig.Adapter.RequestsOf("scopes").Single().Arguments.GetProperty("frameId").GetInt32());
        Assert.Equal(["Locals", "Statics"], scopes.Select(static scope => scope.Name));
        Assert.True(scopes[1].Expensive);
        Assert.Empty(rig.Adapter.RequestsOf("variables"));

        rig.Adapter.Reply(
            "variables",
            """{"variables":[{"name":"x","value":"1","type":"int"},{"name":"list","value":"List<int>","variablesReference":9}]}""");
        var locals = await rig.Session.GetVariablesAsync(scopes[0].VariablesReference, TestContext.Current.CancellationToken);
        Assert.Equal(7, rig.Adapter.RequestsOf("variables").Single().Arguments.GetProperty("variablesReference").GetInt32());
        Assert.Equal(0, locals[0].VariablesReference);
        Assert.Equal(9, locals[1].VariablesReference);
        Assert.Single(rig.Adapter.RequestsOf("variables"));
    }

    [Fact]
    public async Task AStopWithoutAThreadFallsBackToAKnownOne()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Session.GetThreadsAsync(TestContext.Current.CancellationToken);
        await rig.Adapter.SendEventAsync("stopped", """{"reason":"pause"}""");
        await Rig.Until(() => rig.Session.State == DebugSessionState.Stopped);
        Assert.Equal(1, rig.Session.StoppedThreadId);
    }

    [Fact]
    public async Task SteppingResumesAtOnceAndAStopEndsEachStep()
    {
        await using var rig = new Rig();
        await rig.StartAndStopAsync();

        await rig.Session.NextAsync(cancellation: TestContext.Current.CancellationToken);
        Assert.Equal(DebugSessionState.Running, rig.Session.State);
        Assert.Null(rig.Session.StoppedThreadId);
        await rig.StopOnAsync("step");
        Assert.Equal(DebugSessionState.Stopped, rig.Session.State);

        await rig.Session.StepInAsync(cancellation: TestContext.Current.CancellationToken);
        await rig.StopOnAsync("step");
        await rig.Session.StepOutAsync(cancellation: TestContext.Current.CancellationToken);
        await rig.StopOnAsync("step");
        await rig.Session.ContinueAsync(cancellation: TestContext.Current.CancellationToken);
        Assert.Equal(DebugSessionState.Running, rig.Session.State);

        Assert.Equal(["next", "stepIn", "stepOut", "continue"], rig.Adapter.Commands.Skip(rig.Adapter.Commands.Count - 4));
        Assert.All(
            new[] { "next", "stepIn", "stepOut", "continue" },
            command => Assert.Equal(1, rig.Adapter.RequestsOf(command).Single().Arguments.GetProperty("threadId").GetInt32()));
        Assert.Equal(
            [
                DebugSessionState.Configuring, DebugSessionState.Running, DebugSessionState.Stopped, DebugSessionState.Running,
                DebugSessionState.Stopped, DebugSessionState.Running, DebugSessionState.Stopped, DebugSessionState.Running,
                DebugSessionState.Stopped, DebugSessionState.Running,
            ],
            rig.States);
    }

    [Fact]
    public async Task AStopThatOvertakesTheAnswerToTheStepLeavesTheSessionStopped()
    {
        var adapter = FakeAdapter.Create();
        adapter.On("next", async _ =>
        {
            await adapter.SendEventAsync("stopped", """{"reason":"step","threadId":1}""");
            return "{}";
        });
        await using var rig = new Rig(adapter);
        await rig.StartAndStopAsync();
        await rig.Session.NextAsync(cancellation: TestContext.Current.CancellationToken);
        await Rig.Until(() => rig.Stops.Count == 2);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(DebugSessionState.Stopped, rig.Session.State);
        Assert.Equal("step", rig.Session.StopReason);
    }

    [Fact]
    public async Task ARefusedStepPutsTheSessionBackToStopped()
    {
        var adapter = FakeAdapter.Create();
        adapter.On("next", static _ => throw new FakeFailure("cannot step here"));
        await using var rig = new Rig(adapter);
        await rig.StartAndStopAsync();
        var error = await Assert.ThrowsAsync<DapException>(() => rig.Session.NextAsync(cancellation: TestContext.Current.CancellationToken));
        Assert.Contains("cannot step here", error.Message);
        Assert.Equal(DebugSessionState.Stopped, rig.Session.State);
        Assert.Equal(1, rig.Session.StoppedThreadId);
    }

    [Fact]
    public async Task PauseKeepsTheSessionRunningUntilTheAdapterReportsTheStop()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Session.PauseAsync(cancellation: TestContext.Current.CancellationToken);
        Assert.Equal(DebugSessionState.Running, rig.Session.State);
        Assert.Equal(1, rig.Adapter.RequestsOf("pause").Single().Arguments.GetProperty("threadId").GetInt32());
        await rig.StopOnAsync("pause");
        Assert.Equal("pause", rig.Session.StopReason);
    }

    [Fact]
    public async Task AContinuedEventMovesAStoppedSessionToRunning()
    {
        await using var rig = new Rig();
        await rig.StartAndStopAsync();
        await rig.Adapter.SendEventAsync("continued", """{"threadId":1,"allThreadsContinued":true}""");
        await Rig.Until(() => rig.Session.State == DebugSessionState.Running);
    }

    [Fact]
    public async Task AnotherThreadsContinuedEventDoesNotResumeTheStoppedThread()
    {
        await using var rig = new Rig();
        await rig.StartAndStopAsync();
        await rig.Adapter.SendEventAsync("continued", """{"threadId":2,"allThreadsContinued":false}""");
        await rig.Adapter.SendEventAsync("output", """{"output":"marker"}""");
        await Rig.Until(() => rig.Outputs.Count == 1);
        Assert.Equal(DebugSessionState.Stopped, rig.Session.State);
    }

    [Fact]
    public async Task EvaluatePassesTheFrameAndTheContextInTheAdaptersWords()
    {
        await using var rig = new Rig();
        await rig.StartAndStopAsync();
        rig.Adapter.Reply("evaluate", """{"result":"42","type":"int","variablesReference":0}""");
        var hover = await rig.Session.EvaluateAsync("x", 1000, EvaluateContext.Hover, TestContext.Current.CancellationToken);
        var watch = await rig.Session.EvaluateAsync("x + 1", null, EvaluateContext.Watch, TestContext.Current.CancellationToken);
        var repl = await rig.Session.EvaluateAsync("x", cancellation: TestContext.Current.CancellationToken);
        Assert.Equal("42", hover.Result);
        Assert.Equal("int", watch.Type);
        Assert.Equal("42", repl.Result);
        var sent = rig.Adapter.RequestsOf("evaluate");
        Assert.Equal("hover", sent[0].Arguments.GetProperty("context").GetString());
        Assert.Equal(1000, sent[0].Arguments.GetProperty("frameId").GetInt32());
        Assert.Equal("watch", sent[1].Arguments.GetProperty("context").GetString());
        Assert.False(sent[1].Arguments.TryGetProperty("frameId", out _));
        Assert.Equal("repl", sent[2].Arguments.GetProperty("context").GetString());
    }

    [Fact]
    public async Task AFailedEvaluateNamesTheAdaptersReason()
    {
        var adapter = FakeAdapter.Create();
        adapter.On("evaluate", static _ => throw new FakeFailure("name 'y' is not defined"));
        await using var rig = new Rig(adapter);
        await rig.StartAndStopAsync();
        var error = await Assert.ThrowsAsync<DapException>(() => rig.Session.EvaluateAsync("y", cancellation: TestContext.Current.CancellationToken));
        Assert.Contains("not defined", error.Message);
    }

    [Fact]
    public async Task ThreadRequestsAndEventsKeepTheThreadList()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var threads = await rig.Session.GetThreadsAsync(TestContext.Current.CancellationToken);
        Assert.Equal("main", Assert.Single(threads).Name);
        await rig.Adapter.SendEventAsync("thread", """{"reason":"started","threadId":2}""");
        await Rig.Until(() => rig.Session.Threads.Count == 2);
        Assert.Equal("Thread 2", rig.Session.Threads[1].Name);
        await rig.Adapter.SendEventAsync("thread", """{"reason":"exited","threadId":1}""");
        await Rig.Until(() => rig.Session.Threads.Count == 1);
        Assert.Equal(2, rig.Session.Threads[0].Id);
    }

    [Fact]
    public async Task SteppingWithoutAnyKnownThreadAsksTheAdapterForOne()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Session.PauseAsync(cancellation: TestContext.Current.CancellationToken);
        Assert.Equal(["threads", "pause"], rig.Adapter.Commands.Skip(rig.Adapter.Commands.Count - 2));
    }

    [Fact]
    public async Task SteppingWithNoThreadAtAllIsAnError()
    {
        var adapter = FakeAdapter.Create();
        adapter.Reply("threads", """{"threads":[]}""");
        await using var rig = new Rig(adapter);
        await rig.StartAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Session.PauseAsync(cancellation: TestContext.Current.CancellationToken));
    }
}

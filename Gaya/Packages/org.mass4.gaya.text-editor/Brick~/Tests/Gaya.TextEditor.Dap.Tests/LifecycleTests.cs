namespace Gaya.TextEditor.Dap.Tests;

public sealed class LifecycleTests
{
    static DebugSessionOptions Quick(RunInTerminalHandler? terminal = null) =>
        new() { AdapterId = "fake", StopTimeout = TimeSpan.FromMilliseconds(200), RunInTerminal = terminal };

    [Fact]
    public async Task OutputExitAndTerminationEventsReachTheSubscribers()
    {
        await using var rig = new Rig();
        var bp = rig.Breakpoints.Add(Rig.Full("src/a.cs"), 3);
        await rig.StartAsync();
        Assert.True(rig.Breakpoints.Find(bp.Id)!.Verified);
        await rig.Adapter.SendEventAsync("output", """{"output":"hello\n"}""");
        await rig.Adapter.SendEventAsync("output", """{"category":"stderr","output":"oops\n","line":4,"source":{"path":"/w/a.cs"}}""");
        await rig.Adapter.SendEventAsync("exited", """{"exitCode":3}""");
        await rig.Adapter.SendEventAsync("terminated");
        await rig.Session.Ended.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        Assert.Equal(["console", "stderr"], rig.Outputs.Select(static output => output.Category));
        Assert.Equal("hello\n", rig.Outputs[0].Text);
        Assert.Equal(4, rig.Outputs[1].Line);
        Assert.Equal("/w/a.cs", rig.Outputs[1].Source?.Path);
        Assert.Equal([3], rig.Exits);
        Assert.Equal(3, rig.Session.ExitCode);
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
        Assert.Equal<string?[]>([null], [.. rig.Terminations]);
        Assert.Null(rig.Session.TerminationReason);
        Assert.False(rig.Breakpoints.Find(bp.Id)!.Verified);
        Assert.Null(rig.Breakpoints.Find(bp.Id)!.AdapterId);
    }

    [Fact]
    public async Task EventsAfterTerminationChangeNothing()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Adapter.SendEventAsync("terminated");
        await rig.Session.Ended.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        await rig.Adapter.SendEventAsync("stopped", """{"reason":"step","threadId":1}""");
        await rig.Adapter.SendEventAsync("output", """{"output":"late"}""");
        await Rig.Until(() => rig.Outputs.Count == 1);
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
        Assert.Empty(rig.Stops);
    }

    [Fact]
    public async Task UnknownEventsAndRequestsAreIgnoredOrRefusedWithoutHarm()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Adapter.SendEventAsync("somethingNew", """{"a":1}""");
        var answer = await rig.Adapter.SendRequestAsync("startDebugging", """{"request":"launch","configuration":{}}""");
        Assert.False(answer.GetProperty("success").GetBoolean());
        var unknown = await rig.Adapter.SendRequestAsync("neverHeardOf");
        Assert.False(unknown.GetProperty("success").GetBoolean());
        Assert.Equal(DebugSessionState.Running, rig.Session.State);
    }

    [Fact]
    public async Task RunInTerminalIsRefusedWhenTheHostGaveNoCallback()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var answer = await rig.Adapter.SendRequestAsync("runInTerminal", """{"cwd":"/w","args":["dotnet","a.dll"]}""");
        Assert.False(answer.GetProperty("success").GetBoolean());
        Assert.Contains("terminal", answer.GetProperty("message").GetString());
        Assert.Equal(DebugSessionState.Running, rig.Session.State);
    }

    [Fact]
    public async Task RunInTerminalGoesToTheCallbackAndItsAnswerGoesBack()
    {
        DapRunInTerminalArguments? received = null;
        await using var rig = new Rig(options: Quick((arguments, _) =>
        {
            received = arguments;
            return Task.FromResult(new DapRunInTerminalResponse(ProcessId: 4242));
        }));
        await rig.StartAsync();
        Assert.True(rig.Adapter.RequestsOf("initialize")[0].Arguments.GetProperty("supportsRunInTerminalRequest").GetBoolean());
        var answer = await rig.Adapter.SendRequestAsync(
            "runInTerminal", """{"kind":"integrated","cwd":"/w","args":["dotnet","a.dll"],"env":{"A":"1","B":null}}""");
        Assert.True(answer.GetProperty("success").GetBoolean());
        Assert.Equal(4242, answer.GetProperty("body").GetProperty("processId").GetInt32());
        Assert.Equal(["dotnet", "a.dll"], received!.Args);
        Assert.Equal("/w", received.Cwd);
        Assert.Equal("1", received.Env!["A"]);
    }

    [Fact]
    public async Task AFailingRunInTerminalCallbackIsReportedToTheAdapter()
    {
        await using var rig = new Rig(options: Quick(static (_, _) => throw new InvalidOperationException("no shell")));
        await rig.StartAsync();
        var answer = await rig.Adapter.SendRequestAsync("runInTerminal", """{"cwd":"/w","args":["x"]}""");
        Assert.False(answer.GetProperty("success").GetBoolean());
        Assert.Contains("no shell", answer.GetProperty("message").GetString());
    }

    [Fact]
    public async Task StopAsksAnAdapterThatCanTerminateToTerminateAndThenEndsIt()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Session.StopAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("disconnect", rig.Adapter.Commands);
        Assert.Contains("terminate", rig.Adapter.Commands);
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
        Assert.Null(rig.Session.TerminationReason);
        Assert.True(rig.Adapter.Disposals >= 1);
        Assert.Equal<string?[]>([null], [.. rig.Terminations]);
    }

    [Fact]
    public async Task StopDisconnectsAndEndsTheDebuggeeWhenTheAdapterCannotTerminate()
    {
        await using var rig = new Rig(FakeAdapter.Create(terminateSupported: false));
        await rig.StartAsync();
        await rig.Session.StopAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("terminate", rig.Adapter.Commands);
        var disconnect = rig.Adapter.RequestsOf("disconnect").Single();
        Assert.True(disconnect.Arguments.GetProperty("terminateDebuggee").GetBoolean());
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
        Assert.True(rig.Adapter.Disposals >= 1);
    }

    [Fact]
    public async Task StopFallsBackToDisconnectAndThenToKillingAnAdapterThatDoesNotAnswer()
    {
        var adapter = FakeAdapter.Create();
        adapter.Ignore("terminate");
        adapter.Ignore("disconnect");
        await using var rig = new Rig(adapter, Quick());
        await rig.StartAsync();
        await rig.Session.StopAsync(TestContext.Current.CancellationToken).WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        Assert.Contains("terminate", adapter.Commands);
        Assert.Contains("disconnect", adapter.Commands);
        Assert.True(adapter.Disposals >= 1);
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
    }

    [Fact]
    public async Task StopAfterTheSessionEndedOnlyKillsTheAdapter()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Adapter.SendEventAsync("terminated");
        await rig.Session.Ended.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        await rig.Session.StopAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("terminate", rig.Adapter.Commands);
        Assert.DoesNotContain("disconnect", rig.Adapter.Commands);
        Assert.True(rig.Adapter.Disposals >= 1);
    }

    [Fact]
    public async Task StopDuringStartUpStillEndsEverything()
    {
        var adapter = FakeAdapter.Create();
        adapter.Ignore("initialize");
        await using var rig = new Rig(adapter, Quick());
        var starting = rig.Session.StartAsync(TestContext.Current.CancellationToken);
        await adapter.WaitForAsync("initialize");
        await rig.Session.StopAsync(TestContext.Current.CancellationToken).WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<Exception>(() => starting.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
        Assert.True(adapter.Disposals >= 1);
    }

    [Fact]
    public async Task AnAdapterThatCrashesEndsTheSessionWithAReason()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        rig.Adapter.Crash();
        await rig.Session.Ended.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
        Assert.False(string.IsNullOrEmpty(rig.Session.TerminationReason));
        Assert.Equal(rig.Session.TerminationReason, Assert.Single(rig.Terminations));
    }

    [Fact]
    public async Task AnAdapterThatCrashesWhileStoppedFailsTheRequestsThatWait()
    {
        var adapter = FakeAdapter.Create();
        adapter.Ignore("stackTrace");
        await using var rig = new Rig(adapter);
        await rig.StartAndStopAsync();
        var waiting = rig.Session.GetStackTraceAsync(1, cancellation: TestContext.Current.CancellationToken);
        await adapter.WaitForAsync("stackTrace");
        adapter.Crash();
        await Assert.ThrowsAsync<DapException>(() => waiting.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
    }

    [Fact]
    public async Task AnAdapterThatCrashesDuringStartUpFailsTheStart()
    {
        var adapter = FakeAdapter.Create();
        adapter.Ignore("initialize");
        await using var rig = new Rig(adapter);
        var starting = rig.Session.StartAsync(TestContext.Current.CancellationToken);
        await adapter.WaitForAsync("initialize");
        adapter.Crash();
        await Assert.ThrowsAsync<DapException>(() => starting.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
        Assert.False(string.IsNullOrEmpty(rig.Session.TerminationReason));
    }

    [Fact]
    public async Task CancellingTheStartEndsTheSession()
    {
        var adapter = FakeAdapter.Create();
        adapter.Ignore("initialize");
        await using var rig = new Rig(adapter);
        using var cancel = new CancellationTokenSource();
        var starting = rig.Session.StartAsync(cancel.Token);
        await adapter.WaitForAsync("initialize");
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
    }

    [Fact]
    public async Task CancellingARequestAbandonsItAndLeavesTheSessionAlone()
    {
        var adapter = FakeAdapter.Create();
        adapter.Ignore("stackTrace");
        await using var rig = new Rig(adapter);
        await rig.StartAndStopAsync();
        using var cancel = new CancellationTokenSource();
        var waiting = rig.Session.GetStackTraceAsync(1, cancellation: cancel.Token);
        await adapter.WaitForAsync("stackTrace");
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(DebugSessionState.Stopped, rig.Session.State);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => rig.Session.GetScopesAsync(1, new CancellationToken(true)));
    }

    [Fact]
    public async Task DisposingTheSessionKillsTheAdapterAndMayBeRepeated()
    {
        var rig = new Rig();
        await rig.StartAsync();
        await rig.DisposeAsync();
        await rig.DisposeAsync();
        Assert.True(rig.Adapter.Disposals >= 1);
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
    }

    [Fact]
    public async Task ASubscriberThatThrowsDoesNotBreakTheSession()
    {
        await using var rig = new Rig();
        rig.Session.Output += static _ => throw new InvalidOperationException("subscriber bug");
        await rig.StartAsync();
        await rig.Adapter.SendEventAsync("output", """{"output":"a"}""");
        await rig.Adapter.SendEventAsync("output", """{"output":"b"}""");
        await Rig.Until(() => rig.Outputs.Count == 2);
        Assert.Contains(rig.Log, static line => line.Contains("subscriber bug", StringComparison.Ordinal));
    }
}

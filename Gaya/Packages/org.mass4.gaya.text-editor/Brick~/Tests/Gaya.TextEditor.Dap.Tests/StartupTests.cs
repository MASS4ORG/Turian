namespace Gaya.TextEditor.Dap.Tests;

public sealed class StartupTests
{
    const string TwoFilters = """
        "exceptionBreakpointFilters":[{"filter":"uncaught","label":"Uncaught","default":true},{"filter":"all","label":"All"}]
        """;

    [Fact]
    public async Task StartUpFollowsTheProtocolOrderAndEndsRunning()
    {
        await using var rig = new Rig(FakeAdapter.Create(extraCapabilities: TwoFilters));
        rig.Breakpoints.Add(Rig.Full("src/a.cs"), 3);
        rig.Breakpoints.Add(Rig.Full("src/b.cs"), 7);
        await rig.StartAsync();
        Assert.Equal(
            ["initialize", "launch", "setBreakpoints", "setBreakpoints", "setExceptionBreakpoints", "configurationDone"],
            rig.Adapter.Commands);
        Assert.Equal([DebugSessionState.Configuring, DebugSessionState.Running], rig.States);
        Assert.Equal(DebugSessionState.Running, rig.Session.State);
        Assert.True(rig.Session.Capabilities.SupportsConfigurationDoneRequest);
        var sources = rig.Adapter.RequestsOf("setBreakpoints")
            .Select(static request => request.Arguments.GetProperty("source").GetProperty("path").GetString())
            .ToList();
        Assert.Equal([Rig.Full("src/a.cs"), Rig.Full("src/b.cs")], sources);
    }

    [Fact]
    public async Task InitializeTellsTheAdapterAboutTheClientAndLaunchCarriesTheConfiguration()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var initialize = rig.Adapter.RequestsOf("initialize")[0].Arguments;
        Assert.Equal("fake", initialize.GetProperty("adapterID").GetString());
        Assert.True(initialize.GetProperty("linesStartAt1").GetBoolean());
        Assert.Equal("path", initialize.GetProperty("pathFormat").GetString());
        Assert.False(initialize.GetProperty("supportsRunInTerminalRequest").GetBoolean());
        Assert.Equal("app.dll", rig.Adapter.RequestsOf("launch")[0].Arguments.GetProperty("program").GetString());
    }

    [Fact]
    public async Task AnAdapterWithoutConfigurationDoneIsNotSentIt()
    {
        await using var rig = new Rig(FakeAdapter.Create(configurationDoneSupported: false));
        rig.Breakpoints.Add(Rig.Full("src/a.cs"), 3);
        await rig.StartAsync();
        Assert.Equal(["initialize", "launch", "setBreakpoints"], rig.Adapter.Commands);
        Assert.Equal(DebugSessionState.Running, rig.Session.State);
    }

    [Fact]
    public async Task BreakpointsWaitForTheInitializedEventEvenWhenLaunchWasAnsweredFirst()
    {
        await using var rig = new Rig(FakeAdapter.Create(configurationDoneSupported: false, sendInitialized: false));
        rig.Breakpoints.Add(Rig.Full("src/a.cs"), 3);
        var starting = rig.Session.StartAsync(TestContext.Current.CancellationToken);
        await rig.Adapter.WaitForAsync("launch");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(starting.IsCompleted);
        Assert.DoesNotContain("setBreakpoints", rig.Adapter.Commands);
        await rig.Adapter.SendEventAsync("initialized");
        await starting.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        Assert.Equal(["initialize", "launch", "setBreakpoints"], rig.Adapter.Commands);
    }

    [Fact]
    public async Task AttachUsesTheAttachRequest()
    {
        await using var rig = new Rig(options: new DebugSessionOptions { AdapterId = "fake", Start = DebugStartKind.Attach });
        await rig.StartAsync();
        Assert.Equal(["initialize", "attach", "configurationDone"], rig.Adapter.Commands);
    }

    [Fact]
    public async Task ARefusedLaunchFailsTheStartAndEndsTheSessionWithTheReason()
    {
        var adapter = FakeAdapter.Create();
        adapter.On("launch", static _ => throw new FakeFailure("program not found"));
        await using var rig = new Rig(adapter);
        var error = await Assert.ThrowsAsync<DapException>(rig.StartAsync);
        Assert.Contains("program not found", error.Message);
        Assert.Equal(DebugSessionState.Terminated, rig.Session.State);
        Assert.Contains("program not found", rig.Session.TerminationReason);
    }

    [Fact]
    public async Task StartingTwiceIsRefused()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(rig.StartAsync);
    }

    [Fact]
    public async Task OnlyWhatTheAdapterSupportsIsSentOfEachBreakpoint()
    {
        await using var rig = new Rig();
        var path = Rig.Full("src/a.cs");
        var conditional = rig.Breakpoints.Add(path, 3, condition: "x > 1", hitCondition: "5");
        var logpoint = rig.Breakpoints.Add(path, 9, logMessage: "hit {x}");
        var off = rig.Breakpoints.Add(path, 12, enabled: false);
        await rig.StartAsync();
        var sent = rig.Adapter.RequestsOf("setBreakpoints").Single().Arguments.GetProperty("breakpoints");
        var only = Assert.Single(sent.EnumerateArray());
        Assert.Equal(3, only.GetProperty("line").GetInt32());
        Assert.Equal("x > 1", only.GetProperty("condition").GetString());
        Assert.Equal("5", only.GetProperty("hitCondition").GetString());
        Assert.True(rig.Breakpoints.Find(conditional.Id)!.Verified);
        Assert.False(rig.Breakpoints.Find(logpoint.Id)!.Verified);
        Assert.False(rig.Breakpoints.Find(off.Id)!.Verified);
    }

    [Fact]
    public async Task LogpointsAreSentWhenTheAdapterSupportsThem()
    {
        await using var rig = new Rig(FakeAdapter.Create(extraCapabilities: "\"supportsLogPoints\":true"));
        rig.Breakpoints.Add(Rig.Full("src/a.cs"), 9, logMessage: "hit {x}");
        await rig.StartAsync();
        var sent = rig.Adapter.RequestsOf("setBreakpoints").Single().Arguments.GetProperty("breakpoints")[0];
        Assert.Equal("hit {x}", sent.GetProperty("logMessage").GetString());
    }

    [Fact]
    public async Task DefaultExceptionFiltersAreSentAndAChangeWhileRunningIsSentAgain()
    {
        await using var rig = new Rig(FakeAdapter.Create(extraCapabilities: TwoFilters));
        await rig.StartAsync();
        var first = rig.Adapter.RequestsOf("setExceptionBreakpoints").Single();
        Assert.Equal(["uncaught"], first.Arguments.GetProperty("filters").EnumerateArray().Select(static f => f.GetString()));
        Assert.True(rig.Session.ExceptionFilters.Set("all", true));
        var second = (await rig.Adapter.WaitForAsync("setExceptionBreakpoints", 2))[1];
        Assert.Equal(["uncaught", "all"], second.Arguments.GetProperty("filters").EnumerateArray().Select(static f => f.GetString()));
    }

    [Fact]
    public async Task AnAdapterWithoutExceptionFiltersIsNotSentAny()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        Assert.DoesNotContain("setExceptionBreakpoints", rig.Adapter.Commands);
    }
}

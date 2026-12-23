namespace Gaya.TextEditor.Dap.Tests;

public sealed class BreakpointSyncTests
{
    static readonly string A = Rig.Full("src/a.cs");
    static readonly string B = Rig.Full("src/b.cs");

    [Fact]
    public async Task ANewBreakpointWhileRunningIsSentAtOnceForItsFileOnly()
    {
        await using var rig = new Rig();
        rig.Breakpoints.Add(A, 3);
        await rig.StartAsync();
        rig.Breakpoints.Add(B, 5);
        var sent = await rig.Adapter.WaitForAsync("setBreakpoints", 2);
        Assert.Equal(B, sent[1].Arguments.GetProperty("source").GetProperty("path").GetString());
        Assert.Equal(5, sent[1].Arguments.GetProperty("breakpoints")[0].GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task RemovingTheLastBreakpointOfAFileClearsItInTheAdapter()
    {
        await using var rig = new Rig();
        rig.Breakpoints.Add(A, 3);
        await rig.StartAsync();
        rig.Breakpoints.Toggle(A, 3);
        var cleared = (await rig.Adapter.WaitForAsync("setBreakpoints", 2))[1];
        Assert.Equal(A, cleared.Arguments.GetProperty("source").GetProperty("path").GetString());
        Assert.Empty(cleared.Arguments.GetProperty("breakpoints").EnumerateArray());
    }

    [Fact]
    public async Task AFileThatNeverHadBreakpointsSentIsNotCleared()
    {
        await using var rig = new Rig();
        rig.Breakpoints.Toggle(B, 4);
        rig.Breakpoints.Toggle(B, 4);
        await rig.StartAsync();
        rig.Breakpoints.Add(A, 3);
        await rig.Adapter.WaitForAsync("setBreakpoints");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.All(
            rig.Adapter.RequestsOf("setBreakpoints"),
            static request => Assert.Equal(A, request.Arguments.GetProperty("source").GetProperty("path").GetString()));
    }

    [Fact]
    public async Task ChangesWhileStoppedAreSentToo()
    {
        await using var rig = new Rig();
        await rig.StartAndStopAsync();
        var added = rig.Breakpoints.Add(A, 3, condition: "i == 2");
        var sent = await rig.Adapter.WaitForAsync("setBreakpoints");
        Assert.Equal("i == 2", sent[0].Arguments.GetProperty("breakpoints")[0].GetProperty("condition").GetString());
        await Rig.Until(() => rig.Breakpoints.Find(added.Id)!.Verified);
    }

    [Fact]
    public async Task ADisabledBreakpointIsTakenBackFromTheAdapter()
    {
        await using var rig = new Rig();
        var bp = rig.Breakpoints.Add(A, 3);
        await rig.StartAsync();
        Assert.True(rig.Breakpoints.Find(bp.Id)!.Verified);
        rig.Breakpoints.SetEnabled(bp.Id, false);
        var sent = (await rig.Adapter.WaitForAsync("setBreakpoints", 2))[1];
        Assert.Empty(sent.Arguments.GetProperty("breakpoints").EnumerateArray());
        await Rig.Until(() => !rig.Breakpoints.Find(bp.Id)!.Verified);
        Assert.Null(rig.Breakpoints.Find(bp.Id)!.AdapterId);
    }

    [Fact]
    public async Task TheAnswerToSetBreakpointsRecordsVerificationAndTheLineTheAdapterChose()
    {
        var adapter = FakeAdapter.Create();
        adapter.On("setBreakpoints", static arguments =>
        {
            var lines = arguments.GetProperty("breakpoints").EnumerateArray().Select(static b => b.GetProperty("line").GetInt32());
            var answers = lines.Select(static (line, i) =>
                i == 0
                    ? $$"""{"id":{{40 + i}},"verified":true,"line":{{line + 2}}}"""
                    : $$"""{"id":{{40 + i}},"verified":false,"message":"no code here"}""");
            return Task.FromResult<object?>($$"""{"breakpoints":[{{string.Join(",", answers)}}]}""");
        });
        await using var rig = new Rig(adapter);
        var moved = rig.Breakpoints.Add(A, 10);
        var refused = rig.Breakpoints.Add(A, 20);
        await rig.StartAsync();
        var first = rig.Breakpoints.Find(moved.Id)!;
        Assert.True(first.Verified);
        Assert.Equal(40, first.AdapterId);
        Assert.Equal(12, first.ActualLine);
        Assert.Equal(12, first.EffectiveLine);
        Assert.Equal(10, first.Line);
        var second = rig.Breakpoints.Find(refused.Id)!;
        Assert.False(second.Verified);
        Assert.Equal("no code here", second.Message);
        Assert.Equal(20, second.EffectiveLine);
        Assert.NotEmpty(rig.BreakpointChanges);
    }

    [Fact]
    public async Task ABreakpointEventUpdatesTheBreakpointItNames()
    {
        await using var rig = new Rig();
        var bp = rig.Breakpoints.Add(A, 3);
        await rig.StartAsync();
        var adapterId = rig.Breakpoints.Find(bp.Id)!.AdapterId;
        var seen = rig.BreakpointChanges.Count;
        await rig.Adapter.SendEventAsync(
            "breakpoint",
            $$$"""{"reason":"changed","breakpoint":{"id":{{{adapterId}}},"verified":false,"message":"module unloaded"}}""");
        await Rig.Until(() => rig.BreakpointChanges.Count > seen);
        Assert.False(rig.Breakpoints.Find(bp.Id)!.Verified);
        Assert.Equal("module unloaded", rig.Breakpoints.Find(bp.Id)!.Message);
        await rig.Adapter.SendEventAsync(
            "breakpoint", $$$"""{"reason":"changed","breakpoint":{"id":{{{adapterId}}},"verified":true,"line":4}}""");
        await Rig.Until(() => rig.Breakpoints.Find(bp.Id)!.Verified);
        Assert.Equal(4, rig.Breakpoints.Find(bp.Id)!.ActualLine);
        Assert.Equal(A, rig.BreakpointChanges[^1].Single());
    }

    [Fact]
    public async Task ABreakpointEventForAnUnknownIdIsIgnored()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.Adapter.SendEventAsync("breakpoint", """{"reason":"new","breakpoint":{"id":999,"verified":true}}""");
        await rig.Adapter.SendEventAsync("breakpoint", """{"reason":"new","breakpoint":{"verified":true}}""");
        Assert.Empty(rig.BreakpointChanges);
        Assert.Equal(DebugSessionState.Running, rig.Session.State);
    }

    [Fact]
    public async Task ARejectedSetBreakpointsIsLoggedAndDoesNotStopTheSession()
    {
        var adapter = FakeAdapter.Create();
        adapter.On("setBreakpoints", static _ => throw new FakeFailure("bad source"));
        await using var rig = new Rig(adapter);
        rig.Breakpoints.Add(A, 3);
        await rig.StartAsync();
        Assert.Equal(DebugSessionState.Running, rig.Session.State);
        Assert.Contains(rig.Log, static line => line.Contains("bad source", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EditsAfterDisposeAreNotSent()
    {
        var rig = new Rig();
        await rig.StartAsync();
        await rig.DisposeAsync();
        rig.Breakpoints.Add(A, 3);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("setBreakpoints", rig.Adapter.Commands);
    }
}

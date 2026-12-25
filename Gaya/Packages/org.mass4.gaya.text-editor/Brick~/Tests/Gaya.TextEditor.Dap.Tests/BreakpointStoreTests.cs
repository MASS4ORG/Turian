namespace Gaya.TextEditor.Dap.Tests;

public sealed class BreakpointStoreTests
{
    static readonly string A = Rig.Full("src/a.cs");
    static readonly string B = Rig.Full("src/b.cs");

    static int[] Lines(BreakpointStore store, string path) => [.. store.Get(path).Select(static b => b.Line)];

    [Fact]
    public void ToggleAddsABreakpointAndRemovesItAgain()
    {
        var store = new BreakpointStore();
        Assert.True(store.Toggle(A, 5));
        Assert.Equal([5], Lines(store, A));
        Assert.Equal([A], store.Paths);
        Assert.False(store.Toggle(A, 5));
        Assert.Empty(store.Get(A));
        Assert.Empty(store.Paths);
    }

    [Fact]
    public void ToggleRemovesEveryBreakpointOnTheLine()
    {
        var store = new BreakpointStore();
        store.Add(A, 5, column: 3);
        store.Add(A, 5, condition: "x");
        store.Add(A, 6);
        Assert.False(store.Toggle(A, 5));
        Assert.Equal([6], Lines(store, A));
    }

    [Fact]
    public void BreakpointsComeBackInLineOrderWithTheirSettings()
    {
        var store = new BreakpointStore();
        store.Add(A, 9);
        var kept = store.Add(A, 2, 4, "x > 1", "3", "log {x}", false);
        Assert.Equal([2, 9], Lines(store, A));
        var found = store.Find(kept.Id)!;
        Assert.Equal((4, "x > 1", "3", "log {x}", false), (found.Column, found.Condition, found.HitCondition, found.LogMessage, found.Enabled));
        Assert.Equal(2, store.All().Count);
    }

    [Fact]
    public void EditsFindTheirBreakpointByIdAndReportAMissingOne()
    {
        var store = new BreakpointStore();
        var bp = store.Add(A, 2);
        Assert.True(store.SetConditions(bp.Id, "x", "2", null));
        Assert.True(store.SetEnabled(bp.Id, false));
        var edited = store.Find(bp.Id)!;
        Assert.Equal(("x", "2", false), (edited.Condition, edited.HitCondition, edited.Enabled));
        Assert.True(store.Remove(bp.Id));
        Assert.False(store.Remove(bp.Id));
        Assert.False(store.SetEnabled(bp.Id, true));
        Assert.False(store.SetConditions(bp.Id, null, null, null));
        Assert.Null(store.Find(bp.Id));
    }

    [Fact]
    public void PathsAreMadeAbsoluteAndOnWindowsComparedWithoutCase()
    {
        var store = new BreakpointStore();
        store.Add("src/a.cs", 1);
        store.Add(Path.Combine("src", "..", "src", "a.cs"), 2);
        Assert.Equal([1, 2], Lines(store, A));
        Assert.Single(store.Paths);
        if (OperatingSystem.IsWindows())
        {
            store.Add(A.ToUpperInvariant(), 3);
            Assert.Equal([1, 2, 3], Lines(store, A));
            Assert.Single(store.Paths);
            Assert.All(store.All(), static b => Assert.Equal(A, b.Path));
        }
    }

    [Fact]
    public void LinesInsertedAboveMoveTheBreakpointsBelowThemDown()
    {
        var store = new BreakpointStore();
        store.Add(A, 3);
        store.Add(A, 10);
        store.Add(B, 10);
        store.Shift(A, 5, 2);
        Assert.Equal([3, 12], Lines(store, A));
        Assert.Equal([10], Lines(store, B));
    }

    [Fact]
    public void ABreakpointOnTheLineAnInsertionPushesDownMovesWithIt()
    {
        var store = new BreakpointStore();
        store.Add(A, 5);
        store.Shift(A, 5, 1);
        Assert.Equal([6], Lines(store, A));
    }

    [Fact]
    public void LinesDeletedTakeTheirBreakpointsAndPullTheLaterOnesUp()
    {
        var store = new BreakpointStore();
        store.Add(A, 3);
        store.Add(A, 5);
        store.Add(A, 6);
        store.Add(A, 9);
        store.Shift(A, 5, -2);
        Assert.Equal([3, 7], Lines(store, A));
    }

    [Fact]
    public void AShiftForgetsTheLineTheAdapterChoseButKeepsTheVerification()
    {
        var store = new BreakpointStore();
        var bp = store.Add(A, 10);
        store.ApplyAdapterResults(A, [bp], [new DapBreakpoint(7, true, Line: 12)]);
        Assert.Equal(12, store.Find(bp.Id)!.EffectiveLine);
        store.Shift(A, 1, 3);
        var moved = store.Find(bp.Id)!;
        Assert.Equal(13, moved.EffectiveLine);
        Assert.True(moved.Verified);
    }

    [Fact]
    public void AShiftOfNothingOrOfAnUnknownFileRaisesNothing()
    {
        var store = new BreakpointStore();
        var raised = 0;
        store.Add(A, 1);
        store.Changed += _ => raised++;
        store.Shift(A, 1, 0);
        store.Shift(B, 1, 5);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void EditsAndVerificationAreToldApartInTheChangeEvent()
    {
        var store = new BreakpointStore();
        var changes = new List<BreakpointsChange>();
        store.Changed += changes.Add;
        var bp = store.Add(A, 1);
        store.ApplyAdapterResults(A, [bp], [new DapBreakpoint(1, true)]);
        store.ResetVerification();
        store.ResetVerification();
        store.Clear();
        Assert.Equal(
            [BreakpointChangeKind.Edited, BreakpointChangeKind.Verification, BreakpointChangeKind.Verification, BreakpointChangeKind.Edited],
            changes.Select(static change => change.Kind));
        Assert.All(changes.Take(3), static change => Assert.Equal([A], change.Paths));
    }

    [Fact]
    public void AdapterAnswersMatchBreakpointsByIdSoLaterEditsAreNotMisread()
    {
        var store = new BreakpointStore();
        var first = store.Add(A, 1);
        var late = store.Add(A, 2);
        store.ApplyAdapterResults(A, [first], [new DapBreakpoint(5, true)]);
        Assert.True(store.Find(first.Id)!.Verified);
        Assert.False(store.Find(late.Id)!.Verified);
        Assert.Null(store.Find(late.Id)!.AdapterId);
    }

    [Fact]
    public void ARemovedEventClearsWhatTheAdapterSaid()
    {
        var store = new BreakpointStore();
        var bp = store.Add(A, 1);
        store.ApplyAdapterResults(A, [bp], [new DapBreakpoint(5, true)]);
        store.ApplyAdapterEvent(new DapBreakpointEvent("removed", new DapBreakpoint(5, true)));
        Assert.False(store.Find(bp.Id)!.Verified);
        Assert.Null(store.Find(bp.Id)!.AdapterId);
    }

    [Fact]
    public void SerializationKeepsWhatTheUserSetAndDropsWhatTheAdapterSaid()
    {
        var store = new BreakpointStore();
        var bp = store.Add(A, 4, 2, "x", "3", "log", false);
        store.Add(B, 8);
        store.ApplyAdapterResults(A, [bp], [new DapBreakpoint(1, true, Line: 5)]);
        var json = store.Serialize();
        Assert.DoesNotContain("verified", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("adapter", json, StringComparison.OrdinalIgnoreCase);

        var restored = new BreakpointStore();
        restored.Load(json);
        var copy = Assert.Single(restored.Get(A));
        Assert.Equal((4, 2, "x", "3", "log", false), (copy.Line, copy.Column, copy.Condition, copy.HitCondition, copy.LogMessage, copy.Enabled));
        Assert.False(copy.Verified);
        Assert.Null(copy.ActualLine);
        Assert.Equal([8], Lines(restored, B));
    }

    [Fact]
    public void LoadReplacesEverythingAndTellsTheFilesOfBothTheOldAndTheNew()
    {
        var source = new BreakpointStore();
        source.Add(B, 1);
        var target = new BreakpointStore();
        target.Add(A, 1);
        BreakpointsChange? change = null;
        target.Changed += raised => change = raised;
        target.Load(source.Serialize());
        Assert.Empty(target.Get(A));
        Assert.Equal([1], Lines(target, B));
        Assert.Equal(BreakpointChangeKind.Edited, change!.Kind);
        Assert.Equal(2, change.Paths.Count);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    public void ABadDocumentIsRefusedAndLeavesTheStoreAsItWas(string json)
    {
        var store = new BreakpointStore();
        store.Add(A, 1);
        Assert.ThrowsAny<JsonException>(() => store.Load(json));
        Assert.Equal([1], Lines(store, A));
    }

    [Fact]
    public async Task ConcurrentEditsKeepEveryBreakpointWithADistinctId()
    {
        var store = new BreakpointStore();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                store.Add(worker % 2 == 0 ? A : B, i + 1);
                _ = store.Paths;
                _ = store.Get(A);
            }
        })));
        var all = store.All();
        Assert.Equal(800, all.Count);
        Assert.Equal(800, all.Select(static b => b.Id).Distinct().Count());
    }

    [Fact]
    public void ClearRemovesEverythingInOneChange()
    {
        var store = new BreakpointStore();
        store.Add(A, 1);
        store.Add(B, 1);
        var raised = new List<BreakpointsChange>();
        store.Changed += raised.Add;
        store.Clear();
        Assert.Empty(store.All());
        Assert.Equal(2, Assert.Single(raised).Paths.Count);
    }
}

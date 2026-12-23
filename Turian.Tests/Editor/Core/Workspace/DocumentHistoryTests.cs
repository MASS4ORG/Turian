// Closures here run only while the test drives their owner, before its using scope ends.

namespace Turian.Tests.Editor;

/// <summary>A document's own undo stack, and the project's undo service seen as one.</summary>
[Collection(SerialTests.Name)]
public sealed class DocumentHistoryTests
{
    sealed class OlderHistory : IDocumentHistory
    {
        sealed class EmptyLifetime : IDisposable
        {
            public void Dispose() { }
        }

        public bool CanUndo => false;

        public bool CanRedo => false;

        public string? UndoLabel => null;

        public string? RedoLabel => null;

        public void Record(string label, Action undo, Action redo) { }

        public IDisposable BeginGroup(string label) => new EmptyLifetime();

        public void Undo() { }

        public void Redo() { }

        public void Clear() { }
    }

    readonly List<string> ran = [];

    void Record(IDocumentHistory history, string name) =>
        history.Record(name, () => ran.Add($"undo {name}"), () => ran.Add($"redo {name}"));

    /// <summary>Steps undo newest first and redo in order, without running anything when recorded.</summary>
    [Fact]
    public void StepsUndoAndRedoInOrder()
    {
        var history = new DocumentHistory();
        Assert.False(history.CanUndo);
        Assert.Null(history.UndoLabel);
        Assert.Null(history.RedoLabel);
        history.Undo();
        history.Redo();
        Record(history, "a");
        Record(history, "b");
        Assert.Empty(ran);
        Assert.Equal("b", history.UndoLabel);

        history.Undo();
        history.Undo();
        Assert.Equal("a", history.RedoLabel);
        history.Redo();

        Assert.Equal(["undo b", "undo a", "redo a"], ran);
        Assert.True(history.CanUndo);
        Assert.True(history.CanRedo);

        Record(history, "c");
        Assert.False(history.CanRedo);

        history.Clear();
        Assert.False(history.CanUndo);
    }

    /// <summary>The oldest steps are dropped past the limit.</summary>
    [Fact]
    public void TheOldestStepsAreDropped()
    {
        var history = new DocumentHistory(limit: 1);
        Record(history, "a");
        Record(history, "b");

        history.Undo();

        Assert.False(history.CanUndo);
        Assert.Equal(["undo b"], ran);
    }

    /// <summary>Changes a replayed step records on the way are not new steps.</summary>
    [Fact]
    public void ReplayingRecordsNothing()
    {
        var history = new DocumentHistory();
        history.Record("a", () => Record(history, "nested"), static () => { });

        history.Undo();

        Assert.False(history.CanUndo);
        Assert.Equal("a", history.RedoLabel);
    }

    /// <summary>The latest step id exists only while its step is live and unsealed.</summary>
    [Fact]
    public void LatestStepIdTracksLiveHistoryAndReplay()
    {
        var history = new DocumentHistory();
        Guid? undoId = Guid.Empty;
        Guid? redoId = Guid.Empty;

        Assert.Null(history.LatestStepId);
        history.Record("a", () => undoId = history.LatestStepId, () => redoId = history.LatestStepId);
        var stepId = Assert.IsType<Guid>(history.LatestStepId);

        history.Undo();
        Assert.Null(undoId);
        Assert.Null(history.LatestStepId);
        history.Redo();
        Assert.Null(redoId);
        Assert.Null(history.LatestStepId);

        history.Record("b", static () => { }, static () => { });
        Assert.NotEqual(stepId, history.LatestStepId);
        history.Seal();
        Assert.Null(history.LatestStepId);
    }

    /// <summary>Older history implementations keep working with the new optional history members.</summary>
    [Fact]
    public void OlderImplementationsUseDefaultHistoryMembers()
    {
        IDocumentHistory history = new OlderHistory();

        Assert.Null(history.LatestStepId);
        history.Seal();
        Assert.Null(history.LatestStepId);
    }

    /// <summary>A step whose effect fails stays where it was.</summary>
    [Fact]
    public void AFailedStepStaysToBeTriedAgain()
    {
        var history = new DocumentHistory();
        var locked = new StrongBox<bool>(true);
        history.Record("a", () =>
        {
            if (locked.Value)
            {
                throw new IOException("locked");
            }
        }, static () => { });

        history.Undo();
        Assert.Equal("a", history.UndoLabel);
        Assert.False(history.CanRedo);

        locked.Value = false;
        history.Undo();
        Assert.True(history.CanRedo);
    }

    /// <summary>A step that clears the history while it runs leaves it empty.</summary>
    [Fact]
    public void AStepMayClearTheHistory()
    {
        var history = new DocumentHistory();
        history.Record("a", history.Clear, static () => { });

        history.Undo();

        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
    }

    /// <summary>A step recorded on the project's history is one of its steps, made once and replayed through it.</summary>
    [Fact]
    public void TheUndoServiceHistoryRecordsAnAlreadyMadeChange()
    {
        using var harness = new SceneTabsHarness();
        var scene = harness.Open("one");
        var history = new UndoServiceHistory(() => harness.Undo, scene.AssetId);

        Record(history, "Rename");

        Assert.Empty(ran);
        Assert.True(history.CanUndo);
        Assert.Equal("Rename", history.UndoLabel);
        Assert.Equal(scene.AssetId, harness.Undo.History.UndoSteps[^1].Document);

        history.Undo();
        Assert.Equal("Rename", history.RedoLabel);
        Assert.True(history.CanRedo);
        history.Redo();
        Assert.Equal(["undo Rename", "redo Rename"], ran);

        history.Clear();
        Assert.False(history.CanUndo);
    }

    /// <summary>A step that reaches for another document's history does not undo the step before it as well.</summary>
    [Fact]
    public void AStepOfTheUndoServiceHistoryDoesNotStartAnother()
    {
        using var harness = new SceneTabsHarness();
        var scene = harness.Open("one");
        var history = new UndoServiceHistory(() => harness.Undo, scene.AssetId);
        Record(history, "first");
        history.Seal();
        history.Record("second", history.Undo, history.Redo);

        history.Undo();

        Assert.Empty(ran);
        Assert.Equal("first", history.UndoLabel);
        Assert.Equal("second", history.RedoLabel);
    }

    /// <summary>Clearing the project-wide view keeps every step, and one without a service is inert.</summary>
    [Fact]
    public void TheUndoServiceHistoryToleratesNoDocumentAndNoService()
    {
        using var harness = new SceneTabsHarness();
        harness.Open("one");
        var project = new UndoServiceHistory(() => harness.Undo);
        Record(project, "a");

        project.Clear();
        Assert.True(project.CanUndo);

        var none = new UndoServiceHistory(static () => null, Guid.NewGuid());
        Record(none, "b");
        none.Undo();
        none.Redo();
        none.Clear();
        Assert.False(none.CanUndo);
        Assert.False(none.CanRedo);
        Assert.Null(none.UndoLabel);
        Assert.Null(none.RedoLabel);
        Assert.Empty(ran);
    }
}

namespace Gaya.Tests;

/// <summary>The history a host keeps for a document it opened: linear steps, one step per group, a bounded length.</summary>
public sealed class WorkspaceDocumentHistoryTests
{
    /// <summary>Undo and redo move one step at a time and name the step they would act on.</summary>
    [Fact]
    public void StepsUndoAndRedoInOrder()
    {
        var history = new WorkspaceDocumentHistory();
        var log = new List<string>();
        history.Record("One", () => log.Add("undo1"), () => log.Add("redo1"));
        history.Record("Two", () => log.Add("undo2"), () => log.Add("redo2"));

        Assert.Equal("Two", history.UndoLabel);
        history.Undo();
        history.Undo();
        history.Undo();

        Assert.Equal("One", history.RedoLabel);
        history.Redo();

        Assert.Equal(["undo2", "undo1", "redo1"], log);
        Assert.True(history.CanUndo);
        Assert.True(history.CanRedo);
    }

    /// <summary>A new change after an undo ends the redo branch.</summary>
    [Fact]
    public void RecordingDropsTheUndoneSteps()
    {
        var history = new WorkspaceDocumentHistory();
        history.Record("One", static () => { }, static () => { });
        history.Undo();

        history.Record("Two", static () => { }, static () => { });

        Assert.False(history.CanRedo);
        Assert.Equal("Two", history.UndoLabel);
    }

    /// <summary>The changes of a group, nested ones included, are one step that undoes in reverse order.</summary>
    [Fact]
    public void GroupIsOneStep()
    {
        var history = new WorkspaceDocumentHistory();
        var log = new List<string>();

        using (history.BeginGroup("Rename"))
        {
            history.Record("a", () => log.Add("undoA"), () => log.Add("redoA"));
            using (history.BeginGroup("inner"))
            {
                history.Record("b", () => log.Add("undoB"), () => log.Add("redoB"));
            }

            Assert.False(history.CanUndo);
        }

        Assert.Equal("Rename", history.UndoLabel);
        history.Undo();
        history.Redo();

        Assert.Equal(["undoB", "undoA", "redoA", "redoB"], log);
        Assert.False(history.CanRedo);
    }

    /// <summary>A group without changes records nothing, and disposing it twice ends it once.</summary>
    [Fact]
    public void EmptyGroupRecordsNothing()
    {
        var history = new WorkspaceDocumentHistory();

        var group = history.BeginGroup("Nothing");
        group.Dispose();
        group.Dispose();
        history.Record("After", static () => { }, static () => { });

        Assert.Equal("After", history.UndoLabel);
        history.Undo();
        Assert.False(history.CanUndo);
    }

    /// <summary>Only the newest steps are kept, and clearing forgets all of them.</summary>
    [Fact]
    public void LengthIsBoundedAndClearForgets()
    {
        var history = new WorkspaceDocumentHistory();
        for (var index = 0; index < WorkspaceDocumentHistory.Capacity + 5; index++)
        {
            history.Record($"s{index}", static () => { }, static () => { });
        }

        var undone = 0;
        while (history.CanUndo)
        {
            history.Undo();
            undone++;
        }

        Assert.Equal(WorkspaceDocumentHistory.Capacity, undone);
        history.Clear();
        Assert.False(history.CanRedo);
    }
}

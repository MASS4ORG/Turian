namespace Gaya.Tests;

/// <summary>The question about unsaved edits answers exactly once, and a new question cancels the one still open.</summary>
public sealed class UnsavedDocumentsDialogTests
{
    /// <summary>A choice runs its callback once and closes the dialog without a cancellation.</summary>
    [Fact]
    public void DecidingAnswersOnce()
    {
        var dialog = new UnsavedDocumentsDialog();
        var choices = new List<UnsavedChoice>();
        var cancelled = 0;

        dialog.Ask("Save?", choices.Add, () => cancelled++);
        Assert.True(dialog.IsOpen);
        dialog.Decide(UnsavedChoice.Discard);
        dialog.Decide(UnsavedChoice.Save);
        dialog.Dismiss();

        Assert.Equal([UnsavedChoice.Discard], choices);
        Assert.Equal(0, cancelled);
        Assert.False(dialog.IsOpen);
    }

    /// <summary>Dismissing cancels once, and asking again while open cancels the earlier question first.</summary>
    [Fact]
    public void DismissingAndReplacingCancelThePreviousQuestion()
    {
        var dialog = new UnsavedDocumentsDialog();
        var cancelled = 0;

        dialog.Ask("First?", static _ => { }, () => cancelled++);
        dialog.Ask("Second?", static _ => { }, () => cancelled++);
        Assert.Equal(1, cancelled);

        dialog.Dismiss();
        dialog.Dismiss();

        Assert.Equal(2, cancelled);
        Assert.False(dialog.IsOpen);
    }

    /// <summary>A tab marks a conflict before a read-only source, and a plain document gets no marker.</summary>
    [Fact]
    public void TabMarkersOrderConflictBeforeReadOnly()
    {
        var plain = new FakeDocument("id", "a.txt");
        var both = new FakeDocument("id", "b.txt") { IsReadOnly = true, Conflict = "changed" };

        Assert.Empty(WorkspaceTabsChrome.Markers(plain));
        Assert.Equal([Icons.LogWarning, Icons.Lock], WorkspaceTabsChrome.Markers(both));
        var search = Substitute.For<IWorkspaceDocument>();
        search.Icon.Returns(Icons.Search);
        search.Conflict.Returns((string?)null);
        Assert.Equal([Icons.Search], WorkspaceTabsChrome.Markers(search));
        Assert.Equal([Icons.Diff],
            WorkspaceTabsChrome.Markers(new FakeDocument(DiffDocuments.IdPrefix + "a", "a.txt")));
    }
}

using Modifiers = Guinevere.KeyModifiers;

namespace Gaya.TextEditor.Tests;

public sealed class UndoTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly List<string> log = [];

    public void Dispose() => folder.Dispose();

    void RecordOther(string name) =>
        folder.History.RecordOther(name, () => log.Add($"undo {name}"), () => log.Add($"redo {name}"));

    [Fact]
    public void RecordsTypingThatMergesAsOneStep()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");

        foreach (var letter in "abc")
        {
            document.BeginFrame();
            document.State.Type(letter.ToString());
        }

        Assert.Equal(1, folder.History.Steps);
        folder.History.Undo();
        Assert.Equal(string.Empty, document.State.Text);
    }

    [Fact]
    public void InterleavesItsStepsWithTheStepsOfOtherDocuments()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");

        document.State.Type("a");
        RecordOther("B");
        document.BeginFrame();
        document.State.Type("b");

        Assert.Equal(3, folder.History.Steps);
        folder.History.Undo();
        Assert.Equal("a", document.State.Text);
        folder.History.Undo();
        Assert.Equal(["undo B"], log);
        Assert.Equal("a", document.State.Text);
        folder.History.Undo();
        Assert.Equal(string.Empty, document.State.Text);

        folder.History.Redo();
        Assert.Equal("a", document.State.Text);
        folder.History.Redo();
        Assert.Equal(["undo B", "redo B"], log);
        folder.History.Redo();
        Assert.Equal("ab", document.State.Text);
    }

    [Fact]
    public void StartsANewStepAfterAStepOfAnotherDocument()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");
        document.State.Type("a");
        RecordOther("B");

        document.BeginFrame();
        document.State.Type("b");
        document.BeginFrame();
        document.State.Type("c");

        Assert.Equal(3, folder.History.Steps);
        folder.History.Undo();
        Assert.Equal("a", document.State.Text);
    }

    [Fact]
    public void StartsANewStepAfterSaving()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");
        document.State.Type("a");

        Assert.True(document.Save().Succeeded);
        document.BeginFrame();
        document.State.Type("b");

        Assert.Equal(2, folder.History.Steps);
        Assert.Equal(1, folder.History.SealCount);
        Assert.True(document.IsDirty);
        folder.History.Undo();
        Assert.Equal("a", document.State.Text);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void IsDirtyAgainWhenUndoingPastTheSavedText()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");
        document.State.Type("a");
        document.Save();

        folder.History.Undo();
        Assert.True(document.IsDirty);

        folder.History.Redo();
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void IsCleanAgainWhenAnEditIsUndone()
    {
        folder.Write("a.txt", "text");
        var document = folder.Open("a.txt");
        var changes = new List<bool>();
        document.Changed += () => changes.Add(document.IsDirty);

        TestFolder.TypeAtEnd(document, "!");
        Assert.True(document.IsDirty);
        folder.History.Undo();

        Assert.False(document.IsDirty);
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void UndoesAndRedoesThroughTheHistoryWithTheEditorCommands()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");
        document.State.Type("a");

        Assert.True(document.State.Execute(TextWorkspaceDocument.UndoCommand));
        Assert.Equal(string.Empty, document.State.Text);
        Assert.True(folder.History.CanRedo);

        document.State.Execute(TextWorkspaceDocument.RedoCommand);
        Assert.Equal("a", document.State.Text);
    }

    [Fact]
    public void BindsTheUndoKeysToTheHistoryAndCtrlGToTheGoToLineBox()
    {
        folder.Write("a.txt", "");
        var keymap = folder.Open("a.txt").State.Keymap;

        Assert.Equal("gaya.text.undo", keymap.CommandFor(new KeyChord(KeyboardKey.Z, Modifiers.Control)));
        Assert.Equal("gaya.text.redo",
            keymap.CommandFor(new KeyChord(KeyboardKey.Z, Modifiers.Control | Modifiers.Shift)));
        Assert.Equal("gaya.text.redo", keymap.CommandFor(new KeyChord(KeyboardKey.Y, Modifiers.Control)));
        Assert.Equal("gaya.text.goToLine", keymap.CommandFor(new KeyChord(KeyboardKey.G, Modifiers.Control)));
        Assert.Equal("find", keymap.CommandFor(new KeyChord(KeyboardKey.F, Modifiers.Control)));
    }

    [Fact]
    public void AsksForTheGoToLineBoxThroughTheEditorCommand()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");

        document.State.Execute(TextWorkspaceDocument.GoToLineCommand);

        Assert.True(document.GoToLineRequested);
        new TextEditorState("x").Execute(TextWorkspaceDocument.GoToLineCommand);
    }

    [Fact]
    public void LeavesAnEditorItDoesNotOwnToItsOwnUndo()
    {
        var state = new TextEditorState("");
        state.Type("a");

        state.Execute(TextWorkspaceDocument.UndoCommand);
        Assert.Equal(string.Empty, state.Text);

        state.Execute(TextWorkspaceDocument.RedoCommand);
        Assert.Equal("a", state.Text);
    }

    [Fact]
    public void ForgetsTheEditorWhenItCloses()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");
        document.State.Type("a");

        document.Dispose();
        document.State.Execute(TextWorkspaceDocument.UndoCommand);

        Assert.Equal(string.Empty, document.State.Text);
        Assert.True(folder.History.CanUndo);
    }

    [Fact]
    public void DoesNotRecordItsOwnReplaysAsNewSteps()
    {
        folder.Write("a.txt", "");
        var document = folder.Open("a.txt");
        document.State.Type("a");
        RecordOther("B");
        document.BeginFrame();
        document.State.Type("b");

        folder.History.Undo();
        folder.History.Redo();

        Assert.Equal(3, folder.History.Steps);
        Assert.False(folder.History.CanRedo);
    }
}

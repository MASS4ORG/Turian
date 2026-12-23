using Modifiers = Guinevere.KeyModifiers;

namespace Gaya.TextEditor;

public sealed partial class TextWorkspaceDocument
{
    /// <summary>The editor command that undoes through the workspace history.</summary>
    internal const string UndoCommand = "gaya.text.undo";

    /// <summary>The editor command that redoes through the workspace history.</summary>
    internal const string RedoCommand = "gaya.text.redo";

    /// <summary>The editor command that asks the panel for the go-to-line box.</summary>
    internal const string GoToLineCommand = "gaya.text.goToLine";

    // The step this document last recorded, to notice that another document's step came after it.
    Guid? rememberedStepId;
    int lastUndoCount;
    bool replaying;

    static TextWorkspaceDocument()
    {
        EditorCommands.Register(UndoCommand, static state =>
            Dispatch(state, static document => document.history.Undo(), "undo"));
        EditorCommands.Register(RedoCommand, static state =>
            Dispatch(state, static document => document.history.Redo(), "redo"));
        EditorCommands.Register(GoToLineCommand, static state =>
        {
            if (Owners.TryGetValue(state, out var document))
            {
                document.GoToLineRequested = true;
            }
        });
    }

    /// <summary>
    /// Prepares the editor for this frame's input: when another document's step came after this document's latest one,
    /// the next edit must start a step of its own rather than extend one the history can no longer reach.
    /// </summary>
    public void BeginFrame()
    {
        if (history.LatestStepId != rememberedStepId)
        {
            State.Document.BreakUndoGroup();
            rememberedStepId = history.LatestStepId;
        }
    }

    internal IDocumentHistory History => history;

    /// <summary>
    /// Undoes or redoes the latest step when that turns the text from one into the other, and else changes nothing.
    /// </summary>
    /// <returns>False when the text was edited since; true also when the host reverts the step by itself.</returns>
    internal bool Step(bool undo, string from, string to)
    {
        var text = State.Text;
        if (text != from)
        {
            return text == to;
        }

        (undo ? history.Undo : (Action)history.Redo)();
        text = State.Text;
        if (text == to || text == from)
        {
            return true;
        }

        (undo ? history.Redo : (Action)history.Undo)();
        return false;
    }

    // The keys of undo and redo go to the workspace history, so that they interleave with other documents' steps.
    static EditorKeymap CreateKeymap() => EditorKeymap.CreateDefault()
        .Bind(new KeyChord(KeyboardKey.Z, Modifiers.Control), UndoCommand)
        .Bind(new KeyChord(KeyboardKey.Z, Modifiers.Control | Modifiers.Shift), RedoCommand)
        .Bind(new KeyChord(KeyboardKey.Y, Modifiers.Control), RedoCommand)
        .Bind(new KeyChord(KeyboardKey.G, Modifiers.Control), GoToLineCommand);

    static void Dispatch(TextEditorState state, Action<TextWorkspaceDocument> owned, string fallback)
    {
        if (Owners.TryGetValue(state, out var document))
        {
            owned(document);
        }
        else
        {
            state.Execute(fallback);
        }
    }

    // An edit that opened an undo step becomes a step of the workspace history; one that extended the last step
    // is already part of it.
    void OnTextChanged(DocumentChange change)
    {
        var count = State.Document.UndoCount;
        var opened = count > lastUndoCount;
        lastUndoCount = count;
        if (opened && !replaying && change.Edits.Count > 0)
        {
            history.Record(State.Document.UndoLabel ?? "Edit text", () => Replay("undo"), () => Replay("redo"));
            rememberedStepId = history.LatestStepId;
        }

        Publish();
    }

    // Runs the editor's own undo or redo for the step the history reverts or reapplies.
    void Replay(string command)
    {
        replaying = true;
        try
        {
            State.Execute(command);
        }
        finally
        {
            replaying = false;
        }
    }
}

namespace Turian.Editor.Core;

/// <summary>
/// The shared undo and redo history, with changes recorded for one document.
/// </summary>
public interface IDocumentHistory
{
    /// <summary>The latest live, unsealed step owned by this document, or null when it cannot be extended.</summary>
    /// <remarks>Pending edits are recorded first. Intervening edits, replay, saving and clearing invalidate the id.</remarks>
    Guid? LatestStepId => null;

    /// <summary>Ends coalescing into this document's current step after its content is saved.</summary>
    void Seal() { }

    /// <summary>Whether there is a step to undo.</summary>
    bool CanUndo { get; }

    /// <summary>Whether there is a step to redo.</summary>
    bool CanRedo { get; }

    /// <summary>The label of the step Undo would revert, or null.</summary>
    string? UndoLabel { get; }

    /// <summary>The label of the step Redo would reapply, or null.</summary>
    string? RedoLabel { get; }

    /// <summary>Records a change that has already been made.</summary>
    /// <param name="label">What the change was, for the Edit menu.</param>
    /// <param name="undo">Reverts the change.</param>
    /// <param name="redo">Makes the change again.</param>
    void Record(string label, Action undo, Action redo);

    /// <summary>
    /// Makes the changes recorded until the result is disposed one step, such as one edit applied to several objects.
    /// A group opened inside another joins it, and a group without changes records nothing.
    /// </summary>
    /// <param name="label">What the step is, for the Edit menu.</param>
    /// <returns>The open group; disposing it ends it.</returns>
    IDisposable BeginGroup(string label);

    /// <summary>Reverts the latest step.</summary>
    void Undo();

    /// <summary>Reapplies the latest undone step.</summary>
    void Redo();

    /// <summary>Forgets the document's steps, when the content they changed has been replaced.</summary>
    void Clear();
}

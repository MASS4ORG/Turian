namespace Gaya.Sdk;

/// <summary>
/// A document the workspace keeps open as a tab. A host's own tabs implement it, and an editor brick implements it for
/// the sources it edits itself; disposing it closes it.
/// </summary>
public interface IWorkspaceDocument : IDisposable
{
    /// <summary>The id the host gave the source when it opened it; one document is open per id.</summary>
    string Id { get; }

    /// <summary>The id of the document's kind, which decides its layout and panels.</summary>
    string Kind { get; }

    /// <summary>The name shown in the tab.</summary>
    string Title { get; }

    /// <summary>The absolute path of the source file, or null when the document has none.</summary>
    string? SourcePath { get; }

    /// <summary>Whether there are edits that are not written to the source yet.</summary>
    bool IsDirty { get; }

    /// <summary>
    /// The absolute paths of the files with unwritten edits; more than one for a document that edits several, such as
    /// search results.
    /// </summary>
    IReadOnlyCollection<string> UnsavedPaths => IsDirty && SourcePath is { } path ? [path] : [];

    /// <summary>The theme icon shown ahead of the title, or null for none.</summary>
    string? Icon => null;

    /// <summary>Whether the source may not be written, such as one inside an installed brick.</summary>
    bool IsReadOnly { get; }

    /// <summary>
    /// Why the unsaved edits and the source disagree, such as a file changed on disk while dirty; null when they do
    /// not. While set, saving is refused unless it overwrites.
    /// </summary>
    string? Conflict { get; }

    /// <summary>
    /// Whether undoing or redoing one of its steps brings the tab to the front; false while the change already shows in
    /// another tab.
    /// </summary>
    bool ActivateOnUndo => true;

    /// <summary>Raised when the title, dirty state, read-only state or conflict may have changed.</summary>
    event Action? Changed;

    /// <summary>
    /// Writes the edits to the source. A failure leaves the document dirty. The workspace calls it only for a dirty,
    /// writable document, and for a conflicted one only to overwrite.
    /// </summary>
    /// <param name="overwrite">Whether to replace a source that conflicts with the edits.</param>
    /// <returns>Whether the source was written, and why not.</returns>
    DocumentSaveResult Save(bool overwrite = false);

    /// <summary>Drops the unsaved edits and reads the source again, clearing any conflict.</summary>
    void Reload();
}

/// <summary>
/// Optional companion of <see cref="IWorkspaceDocument"/> for a document that shows text, so a host can place the
/// caret on a source position.
/// </summary>
public interface INavigableDocument
{
    /// <summary>Moves the caret to a position and scrolls it into view.</summary>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    void Reveal(int line, int column);
}

/// <summary>
/// A kind of document an editor brick contributes to the workspace through dependency injection. A source it claims
/// opens as its document instead of as an asset tab.
/// </summary>
public interface IWorkspaceDocumentKind
{
    /// <summary>
    /// Stable unique id, which every document of the kind reports as its <see cref="IWorkspaceDocument.Kind"/>.
    /// </summary>
    string Id { get; }

    /// <summary>What the kind is called in menus.</summary>
    string Title { get; }

    /// <summary>Whether this kind edits a source file; asked before every open, so it should be cheap.</summary>
    /// <param name="sourcePath">Absolute path of the source file.</param>
    bool CanOpen(string sourcePath);

    /// <summary>Whether the kind is asked only for a source that no other kind claims.</summary>
    bool IsFallback => false;

    /// <summary>Opens a source; a failure is reported to the user and opens nothing.</summary>
    /// <param name="context">The source and what the workspace provides for it.</param>
    /// <returns>A new document whose id is the context's document id.</returns>
    IWorkspaceDocument Open(DocumentOpenContext context);
}

/// <summary>What a document kind receives to open one document.</summary>
/// <param name="SourcePath">Absolute path of the source file.</param>
/// <param name="DocumentId">The id the document reports, which identifies the source in the workspace.</param>
/// <param name="IsReadOnly">Whether the source may not be written.</param>
/// <param name="History">Where the document records its edits so that Undo and Redo reach them.</param>
public sealed record DocumentOpenContext(
    string SourcePath, string DocumentId, bool IsReadOnly, IDocumentHistory History);

/// <summary>The outcome of saving a document.</summary>
/// <param name="Error">Why the source was not written, or null on success.</param>
public sealed record DocumentSaveResult(string? Error)
{
    /// <summary>The source holds the document's content.</summary>
    public static DocumentSaveResult Saved { get; } = new(Error: null);

    /// <summary>Whether the source holds the document's content.</summary>
    public bool Succeeded => Error is null;

    /// <summary>A save that wrote nothing and left the document dirty.</summary>
    /// <param name="error">Why, in one sentence.</param>
    /// <returns>The failed result.</returns>
    public static DocumentSaveResult Failed(string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        return new(error);
    }
}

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

/// <summary>Opens documents that are not one source file, such as search results, as tabs of the host.</summary>
public interface IDocumentTabs
{
    /// <summary>Activates the tab with an id, or opens one.</summary>
    /// <param name="id">The id of the document.</param>
    /// <param name="create">Creates the document, which must report the id, with the undo history the host keeps for it.</param>
    /// <returns>False when the document could not be created.</returns>
    bool OpenTab(string id, Func<IDocumentHistory, IWorkspaceDocument> create);
}

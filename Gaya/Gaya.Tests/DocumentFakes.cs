namespace Gaya.Tests;

/// <summary>A document an editor kind would open, with switches for the way a saved or opened file can go wrong.</summary>
sealed class FakeDocument(string id, string path) : IWorkspaceDocument, INavigableDocument
{
    /// <inheritdoc />
    public string Id => id;

    /// <inheritdoc />
    public string Kind => FakeKind.KindId;

    /// <inheritdoc />
    public string Title => Path.GetFileName(path);

    /// <inheritdoc />
    public string? SourcePath => path;

    /// <inheritdoc />
    public bool IsDirty { get; set; }

    /// <inheritdoc />
    public bool IsReadOnly { get; set; }

    /// <inheritdoc />
    public string? Conflict { get; set; }

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>What a save does; a throwing function simulates a kind that fails badly.</summary>
    public Func<DocumentSaveResult> OnSave { get; set; } = static () => DocumentSaveResult.Saved;

    /// <summary>Whether a save that reports success leaves the document dirty anyway.</summary>
    public bool StaysDirtyAfterSave { get; set; }

    /// <summary>How many times <see cref="Save"/> ran.</summary>
    public int Saves { get; private set; }

    /// <summary>How many times the document was disposed.</summary>
    public int Disposals { get; private set; }

    /// <summary>The last position the host asked to reveal.</summary>
    public (int Line, int Column)? Revealed { get; private set; }

    /// <summary>Makes the document dirty, as typing does.</summary>
    public void Edit()
    {
        IsDirty = true;
        Changed?.Invoke();
    }

    /// <inheritdoc />
    public DocumentSaveResult Save(bool overwrite = false)
    {
        Saves++;
        var result = OnSave();
        if (result.Succeeded && !StaysDirtyAfterSave)
        {
            IsDirty = false;
            Conflict = null;
        }

        return result;
    }

    /// <inheritdoc />
    public void Reload() => IsDirty = false;

    /// <inheritdoc />
    public void Reveal(int line, int column) => Revealed = (line, column);

    /// <inheritdoc />
    public void Dispose() => Disposals++;
}

/// <summary>An editor kind that claims <c>.txt</c> files and hands out <see cref="FakeDocument"/> instances.</summary>
sealed class FakeKind : IWorkspaceDocumentKind, IDiffDocumentKind
{
    /// <summary>The kind's id and the layout kind of its documents.</summary>
    public const string KindId = "fake.text";

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public string Title => "Fake";

    /// <summary>Every document opened so far.</summary>
    public List<FakeDocument> Opened { get; } = [];

    /// <summary>Whether opening throws, as a kind does when it cannot read a file.</summary>
    public bool FailsToOpen { get; set; }

    /// <summary>Whether the claim check throws.</summary>
    public bool FailsToCheck { get; set; }

    /// <inheritdoc />
    public bool CanOpen(string sourcePath) => FailsToCheck
        ? throw new InvalidOperationException("cannot check")
        : sourcePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public IWorkspaceDocument Open(DocumentOpenContext context)
    {
        if (FailsToOpen)
        {
            throw new IOException("cannot read");
        }

        var document = new FakeDocument(context.DocumentId, context.SourcePath) { IsReadOnly = context.IsReadOnly };
        Opened.Add(document);
        return document;
    }

    /// <inheritdoc />
    public IWorkspaceDocument OpenDiff(IFileComparison comparison, DocumentOpenContext context)
    {
        if (FailsToOpen)
        {
            throw new IOException("cannot compare");
        }

        var document = new FakeDocument(context.DocumentId, comparison.Path) { IsReadOnly = context.IsReadOnly };
        Opened.Add(document);
        return document;
    }
}

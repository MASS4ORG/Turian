namespace Gaya.TextEditor.Lsp;

/// <summary>
/// Connects every opened text document whose file a registered language server serves to that server, and keeps the
/// editor's language providers pointed at it while the document is open.
/// </summary>
/// <param name="host">The language servers of the workspace.</param>
public sealed class LanguageServerExtension(LanguageServerHost host) : ITextDocumentExtension
{
    readonly Lock gate = new();
    readonly List<LspDocument> attached = [];

    /// <inheritdoc />
    public IDisposable? Attach(ITextDocumentHost document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (host.Attach(document.State, document.SourcePath, document.LanguageId, document.ShowNotice)
            is not { } lsp)
        {
            return null;
        }

        var previous = document.State.Language;
        document.State.Language = lsp.Apply(previous);
        document.Saved += lsp.NotifySaved;
        document.SetOutline(lsp.Outline);
        lock (gate)
        {
            attached.Add(lsp);
        }

        return new Attachment(this, document, lsp, previous);
    }

    /// <summary>Applies the work the servers' answers queued for the UI thread; call it on that thread every frame.</summary>
    public void Update()
    {
        LspDocument[] documents;
        lock (gate)
        {
            documents = [.. attached];
        }

        foreach (var document in documents)
        {
            document.Update();
        }
    }

    void Detach(ITextDocumentHost document, LspDocument lsp, LanguageServices previous)
    {
        lock (gate)
        {
            attached.Remove(lsp);
        }

        document.Saved -= lsp.NotifySaved;
        document.SetOutline(null);
        document.State.Language = previous;
        lsp.Dispose();
    }

    // Restores the editor's own providers and closes the document on the server.
    sealed class Attachment(LanguageServerExtension owner, ITextDocumentHost document, LspDocument lsp,
        LanguageServices previous) : IDisposable
    {
        int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Detach(document, lsp, previous);
            }
        }
    }
}

namespace Gaya.TextEditor.Dap;

/// <summary>
/// Gives every text document a breakpoint column, the glyphs of its breakpoints, the line the program stopped on and, while it is
/// stopped, a hover that shows the value under the pointer. The breakpoints themselves live in the shared
/// <see cref="BreakpointStore"/>; each document only mirrors its file's breakpoints and reports the user's clicks and edits.
/// </summary>
/// <param name="controller">The debugging the documents show.</param>
/// <param name="menu">Opens the menu of a line's breakpoint.</param>
public sealed class DebugDocumentExtension(DebugController controller, BreakpointMenu menu) : ITextDocumentExtension
{
    readonly Lock gate = new();
    readonly List<DebugDocument> attached = [];

    /// <inheritdoc />
    public IDisposable? Attach(ITextDocumentHost document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var debug = new DebugDocument(controller, menu, document);
        lock (gate)
        {
            attached.Add(debug);
        }

        return new Attachment(this, debug);
    }

    /// <summary>Brings the attached documents up to date with the breakpoints and the debugging; call it on the UI thread every frame.</summary>
    public void Update()
    {
        DebugDocument[] documents;
        lock (gate)
        {
            documents = [.. attached];
        }

        foreach (var document in documents)
        {
            document.Update();
        }
    }

    void Detach(DebugDocument document)
    {
        lock (gate)
        {
            attached.Remove(document);
        }

        document.Dispose();
    }

    sealed class Attachment(DebugDocumentExtension owner, DebugDocument document) : IDisposable
    {
        int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Detach(document);
            }
        }
    }
}

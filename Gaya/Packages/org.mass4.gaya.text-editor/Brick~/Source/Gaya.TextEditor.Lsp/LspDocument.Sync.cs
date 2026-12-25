namespace Gaya.TextEditor.Lsp;

public sealed partial class LspDocument
{
    IReadOnlyList<MappedDiagnostic> diagnostics = [];
    string? diagnosticResultId;
    int diagnosticsGeneration;

    void OnChanged(EditorChange change)
    {
        var buffer = state.Document.Buffer;
        var version = state.Document.Version;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            var previous = latestBuffer;
            latestBuffer = buffer;
            latestVersion = version;
            if (change.Edits.Count > 0)
            {
                diagnostics = [.. diagnostics.Select(
                    diagnostic => diagnostic with { Shown = Shift(diagnostic.Shown, change.Edits) })];
            }
            queue.Writer.TryWrite(() => SendChangeAsync(previous, buffer, version, change.Edits));
        }
    }

    static TextDiagnostic Shift(TextDiagnostic diagnostic, IReadOnlyList<TextEdit> edits)
    {
        var start = TextEdit.Map(diagnostic.Start, edits);
        var end = TextEdit.Map(diagnostic.Start + diagnostic.Length, edits);
        return diagnostic with { Start = start, Length = Math.Max(0, end - start) };
    }

    async ValueTask SendChangeAsync(ITextBuffer previous, ITextBuffer next, int version, IReadOnlyList<TextEdit> edits)
    {
        if (session is not { IsClosed: false } active || version <= sentVersion)
        {
            return;
        }
        var kind = active.Features.SyncKind;
        var knownVersion = sentVersion;
        sentVersion = version;
        if (kind == TextDocumentSyncKind.None)
        {
            return;
        }
        var incremental = kind == TextDocumentSyncKind.Incremental && edits.Count > 0 && version == knownVersion + 1;
        var changes = incremental
            ? IncrementalChanges(previous, edits)
            : [new TextDocumentContentChangeEvent(null, next.Text)];
        var parameters = new DidChangeTextDocumentParams(new VersionedTextDocumentIdentifier(Uri, version), changes);
        await active.Connection.NotifyAsync(LspMethods.DidChange, parameters).ConfigureAwait(false);
    }

    /// <summary>The edits as the protocol applies them in order: last first, so each position still names the text it
    /// did before the edits after it were made.</summary>
    static List<TextDocumentContentChangeEvent> IncrementalChanges(ITextBuffer previous, IReadOnlyList<TextEdit> edits)
    {
        var changes = new List<TextDocumentContentChangeEvent>(edits.Count);
        for (var i = edits.Count - 1; i >= 0; i--)
        {
            var edit = edits[i];
            var range = new LspRange(
                LspPositions.ToPosition(previous, edit.Start), LspPositions.ToPosition(previous, edit.End));
            changes.Add(new TextDocumentContentChangeEvent(range, TextBufferText.NormalizeLineBreaks(edit.Text)));
        }
        return changes;
    }
}

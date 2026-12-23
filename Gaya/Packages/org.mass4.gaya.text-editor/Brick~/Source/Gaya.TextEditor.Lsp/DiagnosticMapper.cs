namespace Gaya.TextEditor.Lsp;

/// <summary>A diagnostic as the editor shows it, with what the server sent, for a code action request.</summary>
/// <param name="Shown">The editor's diagnostic, moved along with edits.</param>
/// <param name="Source">The server's diagnostic as it was published.</param>
readonly record struct MappedDiagnostic(TextDiagnostic Shown, LspDiagnostic Source);

/// <summary>Turns the server's diagnostics into the editor's, which are ranges of offsets in one buffer.</summary>
static class DiagnosticMapper
{
    /// <summary>The diagnostics whose ranges lie inside the buffer; a range that does not is dropped. A code is shown
    /// after the message.</summary>
    public static IReadOnlyList<MappedDiagnostic> Map(IEnumerable<LspDiagnostic> source, ITextBuffer buffer)
    {
        var mapped = new List<MappedDiagnostic>();
        foreach (var diagnostic in source)
        {
            if (!LspPositions.Fits(buffer, diagnostic.Range))
            {
                continue;
            }
            var (start, end) = LspPositions.ToOffsets(buffer, diagnostic.Range);
            var code = diagnostic.CodeText;
            var message = code.Length == 0 ? diagnostic.Message : $"{diagnostic.Message} ({code})";
            var shown = new TextDiagnostic(start, end - start, Severity(diagnostic.Severity), message)
            {
                Code = code.Length == 0 ? null : code,
                HelpLink = diagnostic.CodeDescription?.Href,
            };
            mapped.Add(new MappedDiagnostic(shown, diagnostic));
        }
        return mapped;
    }

    /// <summary>The editor's severity of the server's; one the server left out counts as an error.</summary>
    public static EditorSeverity Severity(LspSeverity? severity) => severity switch
    {
        LspSeverity.Warning => EditorSeverity.Warning,
        LspSeverity.Information => EditorSeverity.Information,
        LspSeverity.Hint => EditorSeverity.Hint,
        _ => EditorSeverity.Error,
    };
}

/// <summary>Supplies the server's diagnostics of one document to the editor.</summary>
sealed class LspDiagnosticsProvider(LspDocument document) : IDiagnosticsProvider
{
    /// <inheritdoc />
    public Task<IReadOnlyList<TextDiagnostic>> GetDiagnosticsAsync(
        TextSnapshot snapshot, CancellationToken cancellation) =>
        document.GetDiagnosticsAsync(snapshot, cancellation);
}

namespace Gaya.TextEditor.Lsp;

/// <summary>Formats the document or a range of it with the server: whole-document formatting when the server has it and
/// the document is asked for, else range formatting.</summary>
sealed class LspFormattingProvider(LspDocument document) : IFormattingProvider
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<TextEdit>> FormatAsync(TextSnapshot snapshot, int start, int length,
        EditorFormattingOptions options, CancellationToken cancellation)
    {
        if (document.Features is not { } features)
        {
            return [];
        }

        var buffer = snapshot.Buffer;
        var wholeDocument = start <= 0 && length >= buffer.Length;
        var identifier = new TextDocumentIdentifier(document.Uri);
        var protocolOptions = new Protocol.FormattingOptions(options.TabSize, options.InsertSpaces);
        string method;
        object request;
        if (wholeDocument && features.SupportsFormatting)
        {
            (method, request) = (LspMethods.Formatting, new DocumentFormattingParams(identifier, protocolOptions));
        }
        else if (features.SupportsRangeFormatting)
        {
            var range = new LspRange(LspPositions.ToPosition(buffer, start),
                LspPositions.ToPosition(buffer, start + length));
            (method, request) = (LspMethods.RangeFormatting,
                new DocumentRangeFormattingParams(identifier, range, protocolOptions));
        }
        else
        {
            return [];
        }

        var answer = await document.RequestAsync(snapshot.Version, method, request, cancellation)
            .ConfigureAwait(false);
        if (!LspAnnotationResponses.TryGetCurrentArray(document, snapshot.Version, answer, out var result))
        {
            return [];
        }

        return Map(buffer, result.Deserialize(LspJsonContext.Default.ListLspTextEdit) ?? []);
    }

    // One edit that does not fit the text voids the answer, since the others were made for the same layout.
    static List<TextEdit> Map(ITextBuffer buffer, List<LspTextEdit> edits)
    {
        var mapped = new List<TextEdit>(edits.Count);
        foreach (var edit in edits)
        {
            if (edit?.Range is not { } range || edit.NewText is null || !LspPositions.Fits(buffer, range))
            {
                return [];
            }

            var (from, to) = LspPositions.ToOffsets(buffer, range);
            mapped.Add(new TextEdit(from, to - from, TextBufferText.NormalizeLineBreaks(edit.NewText)));
        }

        return mapped;
    }
}

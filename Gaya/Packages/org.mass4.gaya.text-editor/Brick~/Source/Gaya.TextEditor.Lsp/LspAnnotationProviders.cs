namespace Gaya.TextEditor.Lsp;

sealed class LspFoldingProvider(LspDocument document, IFoldingProvider? fallback) : IFoldingProvider
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Guinevere.FoldingRange>> GetFoldingRangesAsync(
        TextSnapshot snapshot, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsFolding: true })
        {
            return fallback is null ? [] : await fallback.GetFoldingRangesAsync(snapshot, cancellation)
                .ConfigureAwait(false);
        }

        var answer = await document.RequestAsync(snapshot.Version, LspMethods.FoldingRange,
            new FoldingRangeParams(new TextDocumentIdentifier(document.Uri)), cancellation).ConfigureAwait(false);
        if (!LspAnnotationResponses.TryGetCurrentArray(document, snapshot.Version, answer, out var result))
        {
            return [];
        }
        var ranges = result.Deserialize(LspJsonContext.Default.ListFoldingRange) ?? [];
        return [.. ranges.Where(range => IsValidRange(range, snapshot.Buffer.LineCount))
            .Select(static range => new Guinevere.FoldingRange(range.StartLine, range.EndLine))];
    }

    static bool IsValidRange(Protocol.FoldingRange range, int lineCount) =>
        range.StartLine >= 0 && range.EndLine > range.StartLine && range.EndLine < lineCount;
}

sealed class LspHighlightProvider(LspDocument document) : IDocumentHighlightProvider
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Guinevere.DocumentHighlight>> GetHighlightsAsync(
        TextSnapshot snapshot, int offset, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsHighlights: true })
        {
            return [];
        }
        var request = new TextDocumentPositionParams(new TextDocumentIdentifier(document.Uri),
            LspPositions.ToPosition(snapshot.Buffer, offset));
        var answer = await document.RequestAsync(snapshot.Version, LspMethods.DocumentHighlight, request, cancellation)
            .ConfigureAwait(false);
        if (!LspAnnotationResponses.TryGetCurrentArray(document, snapshot.Version, answer, out var result))
        {
            return [];
        }
        var highlights = result.Deserialize(LspJsonContext.Default.ListDocumentHighlight) ?? [];
        return MapHighlights(snapshot.Buffer, highlights);
    }

    static List<Guinevere.DocumentHighlight> MapHighlights(
        ITextBuffer buffer, List<Protocol.DocumentHighlight> highlights)
    {
        var mapped = new List<Guinevere.DocumentHighlight>();
        foreach (var highlight in highlights)
        {
            if (!LspPositions.Fits(buffer, highlight.Range))
            {
                continue;
            }
            var (start, end) = LspPositions.ToOffsets(buffer, highlight.Range);
            mapped.Add(new Guinevere.DocumentHighlight(start, end - start, MapKind(highlight.Kind)));
        }
        return mapped;
    }

    static Guinevere.DocumentHighlightKind MapKind(Protocol.DocumentHighlightKind? kind) => kind switch
    {
        Protocol.DocumentHighlightKind.Read => Guinevere.DocumentHighlightKind.Read,
        Protocol.DocumentHighlightKind.Write => Guinevere.DocumentHighlightKind.Write,
        _ => Guinevere.DocumentHighlightKind.Text,
    };
}

sealed class LspInlayHintProvider(LspDocument document) : IInlayHintsProvider
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Guinevere.InlayHint>> GetInlayHintsAsync(
        TextSnapshot snapshot, int startOffset, int endOffset, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsInlayHints: true })
        {
            return [];
        }
        var range = new LspRange(LspPositions.ToPosition(snapshot.Buffer, startOffset),
            LspPositions.ToPosition(snapshot.Buffer, endOffset));
        var request = new InlayHintParams(new TextDocumentIdentifier(document.Uri), range);
        var answer = await document.RequestAsync(snapshot.Version, LspMethods.InlayHint, request, cancellation)
            .ConfigureAwait(false);
        if (!LspAnnotationResponses.TryGetCurrentArray(document, snapshot.Version, answer, out var result))
        {
            return [];
        }
        var hints = result.Deserialize(LspJsonContext.Default.ListInlayHint) ?? [];
        return MapHints(snapshot.Buffer, hints);
    }

    static List<Guinevere.InlayHint> MapHints(ITextBuffer buffer, List<Protocol.InlayHint> hints)
    {
        var mapped = new List<Guinevere.InlayHint>();
        foreach (var hint in hints)
        {
            if (!LspPositions.Fits(buffer, new LspRange(hint.Position, hint.Position)))
            {
                continue;
            }
            mapped.Add(new Guinevere.InlayHint(LspPositions.ToOffset(buffer, hint.Position),
                LspShapes.LabelText(hint), MapKind(hint.Kind), hint.PaddingLeft == true, hint.PaddingRight == true));
        }
        return mapped;
    }

    static Guinevere.InlayHintKind MapKind(Protocol.InlayHintKind? kind) => kind switch
    {
        Protocol.InlayHintKind.Type => Guinevere.InlayHintKind.Type,
        Protocol.InlayHintKind.Parameter => Guinevere.InlayHintKind.Parameter,
        _ => Guinevere.InlayHintKind.Other,
    };
}

static class LspAnnotationResponses
{
    internal static bool TryGetCurrentArray(LspDocument document, int version, JsonElement? answer,
        out JsonElement result)
    {
        result = answer.GetValueOrDefault();
        return version == document.LatestVersion && result.ValueKind == JsonValueKind.Array;
    }
}

namespace Gaya.TextEditor.Lsp;

/// <summary>Supplies the server's hover content of one document to the editor.</summary>
sealed class LspHoverProvider(LspDocument document) : IHoverProvider
{
    /// <inheritdoc />
    public async Task<HoverInfo?> GetHoverAsync(TextSnapshot snapshot, int offset, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsHover: true })
        {
            return null;
        }
        var request = new TextDocumentPositionParams(new TextDocumentIdentifier(document.Uri),
            LspPositions.ToPosition(snapshot.Buffer, offset));
        var answer = await document.RequestAsync(snapshot.Version, LspMethods.Hover, request, cancellation)
            .ConfigureAwait(false);
        if (answer?.Deserialize(LspJsonContext.Default.Hover) is not { } hover
            || Text(hover.Contents) is not { Length: > 0 } text)
        {
            return null;
        }
        var buffer = snapshot.Buffer;
        var (start, end) = hover.Range is { } range && LspPositions.Fits(buffer, range)
            ? LspPositions.ToOffsets(buffer, range)
            : TextNavigation.WordAt(buffer, offset);
        return new HoverInfo(start, end - start, text);
    }

    /// <summary>The Markdown of hover contents: a string, marked-up content, a marked string (shown as a code block) or
    /// a list.</summary>
    internal static string Text(JsonElement contents) => contents.ValueKind switch
    {
        JsonValueKind.String => contents.GetString() ?? string.Empty,
        JsonValueKind.Array => string.Join(
            "\n\n", contents.EnumerateArray().Select(static part => Text(part)).Where(static part => part.Length > 0)),
        JsonValueKind.Object when contents.TryGetProperty("language", out var language)
            && contents.TryGetProperty("value", out var value)
            => $"```{language.GetString()}\n{value.GetString()}\n```",
        JsonValueKind.Object => LspShapes.MarkupText(contents),
        _ => string.Empty,
    };
}

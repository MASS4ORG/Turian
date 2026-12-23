namespace Gaya.TextEditor.Lsp;

/// <summary>Decides what can be renamed at a place: what the server says (<c>textDocument/prepareRename</c>) when it
/// prepares, else the word there.</summary>
sealed class LspRenameProvider(LspDocument document) : IRenameProvider
{
    /// <inheritdoc />
    public async Task<RenameTarget?> PrepareAsync(TextSnapshot snapshot, int offset, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsRename: true } features)
        {
            return null;
        }

        var buffer = snapshot.Buffer;
        if (!features.PreparesRename)
        {
            return WordAt(buffer, offset);
        }

        var request = new PrepareRenameParams(
            new TextDocumentIdentifier(document.Uri), LspPositions.ToPosition(buffer, offset));
        var answer = await document.RequestWithErrorAsync(snapshot.Version, LspMethods.PrepareRename, request,
            cancellation).ConfigureAwait(false);
        if (answer.Error is { } error)
        {
            document.Tell($"Rename: {error}");
            return null;
        }

        if (snapshot.Version != document.LatestVersion)
        {
            return null;
        }

        if (answer.Result is not { } result)
        {
            document.Tell("This element cannot be renamed.");
            return null;
        }

        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("defaultBehavior", out var behavior)
            && behavior.ValueKind == JsonValueKind.True)
        {
            return WordAt(buffer, offset);
        }

        if (LspShapes.PrepareRename(result) is not { } prepared || !LspPositions.Fits(buffer, prepared.Range))
        {
            return null;
        }

        var (start, end) = LspPositions.ToOffsets(buffer, prepared.Range);
        return new RenameTarget(start, end - start, prepared.Placeholder ?? buffer.GetText(start, end - start));
    }

    static RenameTarget? WordAt(ITextBuffer buffer, int offset)
    {
        var (start, end) = TextNavigation.WordAt(buffer, offset);
        return end > start ? new RenameTarget(start, end - start, buffer.GetText(start, end - start)) : null;
    }
}

/// <summary>Offers the server's code actions for the selection, with the diagnostics that touch it; an item's tag holds
/// the server's action for the document to run when it is chosen.</summary>
sealed class LspCodeActionProvider(LspDocument document) : ICodeActionProvider
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CodeActionItem>> GetCodeActionsAsync(TextSnapshot snapshot, int start, int length,
        IReadOnlyList<TextDiagnostic> diagnostics, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsCodeActions: true })
        {
            return [];
        }

        var buffer = snapshot.Buffer;
        var range = new LspRange(
            LspPositions.ToPosition(buffer, start), LspPositions.ToPosition(buffer, start + length));
        var context = new CodeActionContext(
            document.ServerDiagnosticsFor(buffer, diagnostics), null, CodeActionTriggerKind.Invoked);
        var request = new CodeActionParams(new TextDocumentIdentifier(document.Uri), range, context);
        var answer = await document.RequestAsync(snapshot.Version, LspMethods.CodeAction, request, cancellation)
            .ConfigureAwait(false);
        if (!LspAnnotationResponses.TryGetCurrentArray(document, snapshot.Version, answer, out var result))
        {
            return [];
        }

        return [.. LspShapes.CodeActions(result).Where(static action => action.Disabled is null)
            .Select(static action =>
                new CodeActionItem(action.Title, action.Kind, action.IsPreferred == true, action))];
    }
}

/// <summary>Lists the symbols of the document (<c>textDocument/documentSymbol</c>), whether the server answers with
/// nested symbols or flat symbol information.</summary>
sealed class LspOutlineProvider(LspDocument document) : IOutlineProvider
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<OutlineSymbol>?> GetSymbolsAsync(
        TextSnapshot snapshot, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsDocumentSymbols: true })
        {
            return null;
        }

        var request = new DocumentSymbolParams(new TextDocumentIdentifier(document.Uri));
        var answer = await document.RequestWithErrorAsync(snapshot.Version, LspMethods.DocumentSymbol, request,
            cancellation).ConfigureAwait(false);
        if (answer.Error is not null || snapshot.Version != document.LatestVersion)
        {
            return null;
        }

        try
        {
            return answer.Result is { } result ? [.. LspShapes.DocumentSymbols(result).Select(Map)] : [];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static OutlineSymbol Map(DocumentSymbol symbol) => new(symbol.Name, symbol.Kind.ToString(),
        symbol.Detail ?? string.Empty, symbol.SelectionRange.Start.Line, symbol.SelectionRange.Start.Character,
        [.. (symbol.Children ?? []).Select(Map)]);
}

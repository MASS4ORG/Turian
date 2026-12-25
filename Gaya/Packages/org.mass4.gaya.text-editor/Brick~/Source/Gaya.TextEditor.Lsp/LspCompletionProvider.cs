using System.Runtime.CompilerServices;

namespace Gaya.TextEditor.Lsp;

/// <summary>Supplies the server's completions of one document to the editor, and resolves an item by sending the server
/// back exactly what it sent. When the server has no completion the provider it replaced answers instead.</summary>
sealed class LspCompletionProvider(LspDocument document, ICompletionProvider? fallback) : ICompletionProvider
{
    readonly ConditionalWeakTable<EditorCompletionItem, CompletionOrigin> origins = [];

    /// <inheritdoc />
    public async Task<EditorCompletionList?> GetCompletionsAsync(
        TextSnapshot snapshot, int offset, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsCompletion: true } features)
        {
            return fallback is null
                ? null
                : await fallback.GetCompletionsAsync(snapshot, offset, cancellation).ConfigureAwait(false);
        }
        var buffer = snapshot.Buffer;
        var request = new CompletionParams(
            new TextDocumentIdentifier(document.Uri),
            LspPositions.ToPosition(buffer, offset),
            Context(buffer, offset, features));
        var answer = await document.RequestAsync(snapshot.Version, LspMethods.Completion, request, cancellation)
            .ConfigureAwait(false);
        var options = features.Capabilities.CompletionProvider;
        return answer is { } result
            ? CompletionMapper.Map(result, snapshot, offset, options, origins.AddOrUpdate)
            : null;
    }

    /// <inheritdoc />
    public async Task<EditorCompletionItem> ResolveAsync(EditorCompletionItem item, CancellationToken cancellation)
    {
        if (!origins.TryGetValue(item, out var origin) || document.Features is not { ResolvesCompletion: true })
        {
            return item;
        }
        var answer = await document
            .RequestAsync(origin.Snapshot.Version, LspMethods.CompletionResolve, origin.Raw, cancellation)
            .ConfigureAwait(false);
        return answer?.Deserialize(LspJsonContext.Default.CompletionItem) is { } resolved
            ? CompletionMapper.Resolve(item, resolved, origin.Snapshot.Buffer)
            : item;
    }

    static CompletionContext Context(ITextBuffer buffer, int offset, ServerFeatures features)
    {
        var typed = offset > 0 ? buffer[offset - 1].ToString() : null;
        return typed is not null && features.CompletionTriggerCharacters.Contains(typed)
            ? new CompletionContext(CompletionTriggerKind.TriggerCharacter, typed)
            : new CompletionContext(CompletionTriggerKind.Invoked);
    }
}

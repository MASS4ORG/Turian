using System.Collections.Concurrent;

namespace Gaya.TextEditor.Lsp;

/// <summary>Colors the document with the server's semantic tokens: the whole document when the server answers for it,
/// else one range over all of it.</summary>
sealed class LspSemanticTokensProvider(LspDocument document) : ISemanticTokensProvider
{
    SemanticTokenDecoder? decoder;
    ServerCapabilities? decoderFor;

    /// <inheritdoc />
    public async Task<IReadOnlyList<SemanticToken>> GetTokensAsync(
        TextSnapshot snapshot, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsSemanticTokens: true } features)
        {
            return [];
        }

        var capabilities = features.Capabilities;
        var identifier = new TextDocumentIdentifier(document.Uri);
        var (method, request) = capabilities.SemanticTokensFull
            ? (LspMethods.SemanticTokensFull, (object)new SemanticTokensParams(identifier))
            : (LspMethods.SemanticTokensRange, new SemanticTokensRangeParams(identifier,
                new LspRange(new LspPosition(0, 0), LspPositions.ToPosition(snapshot.Buffer, snapshot.Buffer.Length))));
        var answer = await document.RequestAsync(snapshot.Version, method, request, cancellation)
            .ConfigureAwait(false);
        if (answer is not { ValueKind: JsonValueKind.Object } result || snapshot.Version != document.LatestVersion
            || result.Deserialize(LspJsonContext.Default.SemanticTokens)?.Data is not { } data)
        {
            return [];
        }

        return DecoderFor(capabilities)?.Decode(snapshot.Buffer, data) ?? [];
    }

    // The decoder is kept while the server's announced capabilities are the same ones, so its legend is read once.
    SemanticTokenDecoder? DecoderFor(ServerCapabilities capabilities)
    {
        if (!ReferenceEquals(decoderFor, capabilities))
        {
            decoder = capabilities.SemanticLegend is { } legend ? new SemanticTokenDecoder(legend) : null;
            decoderFor = capabilities;
        }

        return decoder;
    }
}

/// <summary>Turns the relative integers of a semantic tokens answer into the editor's tokens, naming types and
/// modifiers by the server's legend. A token the legend does not name, or one that does not lie inside a line of the text, is
/// skipped.</summary>
sealed class SemanticTokenDecoder(SemanticTokensLegend legend)
{
    const int TokenWidth = 5;

    // A modifier list is shared by every token with the same bits, since the editor keys its styles by the list.
    readonly ConcurrentDictionary<int, IReadOnlyList<string>?> modifierLists = new();

    /// <summary>The tokens of an answer's data: per token the line and start deltas, the length, the type index and the
    /// modifier bits.</summary>
    public List<SemanticToken> Decode(ITextBuffer buffer, IReadOnlyList<int> data)
    {
        var tokens = new List<SemanticToken>(data.Count / TokenWidth);
        var line = 0;
        var character = 0;
        for (var index = 0; index + TokenWidth <= data.Count; index += TokenWidth)
        {
            if (data[index] < 0 || data[index + 1] < 0)
            {
                break;
            }

            line += data[index];
            character = data[index] == 0 ? character + data[index + 1] : data[index + 1];
            if (TypeOf(data[index + 3]) is { } type && Fits(buffer, line, character, data[index + 2]))
            {
                tokens.Add(new SemanticToken(buffer.LineStart(line) + character, data[index + 2], type,
                    ModifiersOf(data[index + 4])));
            }
        }

        return tokens;
    }

    string? TypeOf(int index) => index >= 0 && index < legend.TokenTypes.Count ? legend.TokenTypes[index] : null;

    static bool Fits(ITextBuffer buffer, int line, int character, int length) =>
        length > 0 && line < buffer.LineCount && (long)character + length <= buffer.LineLength(line);

    IReadOnlyList<string>? ModifiersOf(int bits) => bits == 0 ? null : modifierLists.GetOrAdd(bits, Resolve);

    IReadOnlyList<string>? Resolve(int bits)
    {
        var names = new List<string>();
        for (var bit = 0; bit < legend.TokenModifiers.Count && bit < 32; bit++)
        {
            if ((bits & (1 << bit)) != 0)
            {
                names.Add(legend.TokenModifiers[bit]);
            }
        }

        return names.Count == 0 ? null : names;
    }
}

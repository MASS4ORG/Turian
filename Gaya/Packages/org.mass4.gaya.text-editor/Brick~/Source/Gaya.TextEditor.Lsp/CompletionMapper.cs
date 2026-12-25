namespace Gaya.TextEditor.Lsp;

/// <summary>What a mapped completion item remembers of the server's item: the item as the server sent it, which
/// resolving sends back unchanged, and the snapshot its positions belong to.</summary>
/// <param name="Raw">The item exactly as the server sent it.</param>
/// <param name="Snapshot">The snapshot the completion was asked for.</param>
sealed record CompletionOrigin(JsonElement Raw, TextSnapshot Snapshot);

/// <summary>Turns the server's completion items into the editor's.</summary>
static class CompletionMapper
{
    /// <summary>The editor's list for a completion answer, with each item's origin handed to
    /// <paramref name="remember"/>; null when the answer has no items.</summary>
    public static EditorCompletionList? Map(JsonElement answer, TextSnapshot snapshot, int offset,
        CompletionOptions? options, Action<EditorCompletionItem, CompletionOrigin> remember)
    {
        var list = LspShapes.CompletionList(answer);
        if (list.Items.Count == 0)
        {
            return null;
        }
        var raw = RawItems(answer);
        var buffer = snapshot.Buffer;
        var edits = list.Items.Select(item => ItemRange(item, list.ItemDefaults, buffer, offset)).ToList();
        var firstEdit = edits.Min(static range => range?.Start ?? int.MaxValue);
        var listStart = Math.Min(TextNavigation.WordAt(buffer, offset).Start, firstEdit);
        var items = new List<EditorCompletionItem>(list.Items.Count);
        for (var i = 0; i < list.Items.Count; i++)
        {
            var mapped = Map(list.Items[i], list.ItemDefaults, options, buffer, offset, listStart, edits[i]);
            items.Add(mapped);
            remember(mapped, new CompletionOrigin(WithDefaultData(raw[i], list.Items[i], list.ItemDefaults), snapshot));
        }
        return new EditorCompletionList(listStart, items);
    }

    /// <summary>The item with the documentation, detail and additional edits of its resolved copy, which are what the
    /// client asked the server to fill in.</summary>
    public static EditorCompletionItem Resolve(
        EditorCompletionItem item, LspCompletionItem resolved, ITextBuffer buffer)
    {
        var documentation = LspShapes.MarkupText(resolved.Documentation);
        return item with
        {
            Documentation = documentation.Length == 0 ? item.Documentation : documentation,
            Detail = resolved.Detail ?? item.Detail,
            AdditionalEdits = AdditionalEdits(resolved, buffer) ?? item.AdditionalEdits,
        };
    }

    static EditorCompletionItem Map(LspCompletionItem item, CompletionItemDefaults? defaults,
        CompletionOptions? options, ITextBuffer buffer, int offset, int listStart,
        (int Start, int End, string Text)? range)
    {
        var snippet = (item.InsertTextFormat ?? defaults?.InsertTextFormat) == InsertTextFormat.Snippet;
        var insert = range?.Text ?? item.TextEditText ?? item.InsertText;
        insert = snippet && insert is not null ? SnippetText.Strip(insert) : insert;
        var documentation = LspShapes.MarkupText(item.Documentation);
        var inserted = insert == item.Label ? null : insert;
        return new EditorCompletionItem(item.Label, SyntaxOf(item.Kind), DetailOf(item), inserted)
        {
            Documentation = documentation.Length == 0 ? null : documentation,
            FilterText = item.FilterText,
            SortText = item.SortText,
            ReplaceStart = range is { } edit && edit.Start != listStart ? edit.Start : null,
            ReplaceLength = range is { } replaced && replaced.End > offset ? replaced.End - replaced.Start : null,
            AdditionalEdits = AdditionalEdits(item, buffer),
            CommitCharacters = CommitCharacters(
                item.CommitCharacters ?? defaults?.CommitCharacters ?? options?.AllCommitCharacters),
        };
    }

    /// <summary>The range an accepted item replaces and the text it puts there, or null when the item has no usable
    /// edit.</summary>
    static (int Start, int End, string Text)? ItemRange(
        LspCompletionItem item, CompletionItemDefaults? defaults, ITextBuffer buffer, int offset)
    {
        if (LspShapes.EditOf(item, defaults) is not { } edit || !LspPositions.Fits(buffer, edit.Insert))
        {
            return null;
        }
        var (start, end) = LspPositions.ToOffsets(buffer, edit.Insert);
        return start <= offset ? (start, end, edit.NewText) : null;
    }

    static string? DetailOf(LspCompletionItem item)
    {
        if (item.Detail is not null)
        {
            return item.Detail;
        }
        var joined = $"{item.LabelDetails?.Detail}{item.LabelDetails?.Description}";
        return joined.Length == 0 ? null : joined;
    }

    static IReadOnlyList<TextEdit>? AdditionalEdits(LspCompletionItem item, ITextBuffer buffer)
    {
        if (item.AdditionalTextEdits is not { Count: > 0 } edits)
        {
            return null;
        }
        return [.. edits.Where(edit => LspPositions.Fits(buffer, edit.Range)).Select(edit =>
        {
            var (start, end) = LspPositions.ToOffsets(buffer, edit.Range);
            return new TextEdit(start, end - start, TextBufferText.NormalizeLineBreaks(edit.NewText));
        })];
    }

    static List<char>? CommitCharacters(IEnumerable<string>? characters)
    {
        var single = characters?.Where(static text => text.Length == 1).Select(static text => text[0]).ToList();
        return single is { Count: > 0 } ? single : null;
    }

    static List<JsonElement> RawItems(JsonElement answer) => answer.ValueKind switch
    {
        JsonValueKind.Array => [.. answer.EnumerateArray()],
        _ when answer.TryGetProperty("items", out var items) => [.. items.EnumerateArray()],
        _ => [],
    };

    /// <summary>The item as the server sent it, plus the list's default data when the item has none, as resolving needs
    /// it.</summary>
    static JsonElement WithDefaultData(JsonElement raw, LspCompletionItem item, CompletionItemDefaults? defaults)
    {
        if (item.Data is not null || defaults?.Data is not { } data
            || JsonNode.Parse(raw.GetRawText()) is not JsonObject node)
        {
            return raw;
        }
        node["data"] = JsonNode.Parse(data.GetRawText());
        return FileUris.ToElement(node);
    }

    static SyntaxKind SyntaxOf(CompletionItemKind? kind) => kind switch
    {
        CompletionItemKind.Method or CompletionItemKind.Function or CompletionItemKind.Constructor
            => SyntaxKind.Function,
        CompletionItemKind.Class or CompletionItemKind.Interface or CompletionItemKind.Struct or CompletionItemKind.Enum
            or CompletionItemKind.Module or CompletionItemKind.TypeParameter or CompletionItemKind.Reference
            or CompletionItemKind.Event or CompletionItemKind.Unit => SyntaxKind.Type,
        CompletionItemKind.Keyword => SyntaxKind.Keyword,
        CompletionItemKind.Snippet => SyntaxKind.Preprocessor,
        CompletionItemKind.Constant or CompletionItemKind.EnumMember or CompletionItemKind.Value => SyntaxKind.Constant,
        CompletionItemKind.Operator => SyntaxKind.Operator,
        _ => SyntaxKind.Plain,
    };
}

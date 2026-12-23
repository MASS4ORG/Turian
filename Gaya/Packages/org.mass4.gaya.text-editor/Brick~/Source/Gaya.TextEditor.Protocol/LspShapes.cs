namespace Gaya.TextEditor.Protocol;

/// <summary>The edit an accepted completion makes, whichever form the item gave it in.</summary>
/// <param name="Insert">The range to replace when inserting.</param>
/// <param name="Replace">The range to replace when replacing; the same as <paramref name="Insert"/> for a plain edit.</param>
/// <param name="NewText">The text to put in.</param>
public sealed record CompletionEdit(LspRange Insert, LspRange Replace, string NewText);

/// <summary>Reads the results that the protocol lets take several shapes (a list or an object, a location or a link, a command or
/// a code action, a string or marked-up content) into one typed shape each. Anything unexpected reads as empty.</summary>
public static class LspShapes
{
    /// <summary>A completion answer as a list: a bare array of items, a list object, or null for none.</summary>
    public static CompletionList CompletionList(JsonElement result) => result.ValueKind switch
    {
        JsonValueKind.Array => new CompletionList(false, result.Deserialize(LspJsonContext.Default.ListCompletionItem) ?? []),
        JsonValueKind.Object => result.Deserialize(LspJsonContext.Default.CompletionList) ?? new CompletionList(false, []),
        _ => new CompletionList(false, []),
    };

    /// <summary>The edit of a completion item: its <c>textEdit</c> as a plain or insert-replace edit, else the list's default range
    /// with the item's <c>textEditText</c>, <c>insertText</c> or label; null when it gives no range.</summary>
    public static CompletionEdit? EditOf(CompletionItem item, CompletionItemDefaults? defaults) =>
        item.TextEdit is { ValueKind: JsonValueKind.Object } edit ? ItemEdit(edit) : DefaultEdit(item, defaults?.EditRange);

    static CompletionEdit? ItemEdit(JsonElement edit) =>
        RangesOf(edit) is { } ranges ? new CompletionEdit(ranges.Insert, ranges.Replace, JsonPayload.Text(edit, "newText") ?? string.Empty) : null;

    static CompletionEdit? DefaultEdit(CompletionItem item, JsonElement? range) =>
        range is { ValueKind: JsonValueKind.Object } found && RangesOf(found) is { } ranges
            ? new CompletionEdit(ranges.Insert, ranges.Replace, item.TextEditText ?? item.InsertText ?? item.Label)
            : null;

    /// <summary>Text from a string, marked-up content, a marked string, or an array of them joined by blank lines.</summary>
    public static string MarkupText(JsonElement? content) => content is { } value
        ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Object => JsonPayload.Text(value, "value") ?? string.Empty,
            JsonValueKind.Array => string.Join("\n\n", value.EnumerateArray().Select(static part => MarkupText(part))),
            _ => string.Empty,
        }
        : string.Empty;

    /// <summary>The text of a parameter's label, whether the server sent a string or offsets into the signature's label.</summary>
    public static string ParameterLabel(SignatureInformation signature, ParameterInformation parameter)
    {
        if (parameter.Label.ValueKind == JsonValueKind.String)
        {
            return parameter.Label.GetString() ?? string.Empty;
        }
        if (parameter.Label.ValueKind == JsonValueKind.Array && parameter.Label.GetArrayLength() == 2)
        {
            var from = Math.Clamp(parameter.Label[0].GetInt32(), 0, signature.Label.Length);
            var to = Math.Clamp(parameter.Label[1].GetInt32(), from, signature.Label.Length);
            return signature.Label[from..to];
        }
        return string.Empty;
    }

    /// <summary>A definition-like answer as locations: one location, several, or links (taken at their selection range).</summary>
    public static IReadOnlyList<LspLocation> Locations(JsonElement result) =>
        [.. Items(result).Select(static item => ToLocation(item)).OfType<LspLocation>()];

    /// <summary>A definition-like answer as links: a plain location becomes a link whose range and selection are the same.</summary>
    public static IReadOnlyList<LspLocationLink> LocationLinks(JsonElement result) =>
        [.. Items(result).Select(static item => ToLink(item)).OfType<LspLocationLink>()];

    /// <summary>A document symbols answer as a tree: hierarchical symbols as they are, flat symbol information as childless symbols.</summary>
    public static IReadOnlyList<DocumentSymbol> DocumentSymbols(JsonElement result)
    {
        var symbols = new List<DocumentSymbol>();
        foreach (var item in Items(result))
        {
            if (item.TryGetProperty("location", out _))
            {
                var flat = item.Deserialize(LspJsonContext.Default.SymbolInformation)!;
                symbols.Add(new DocumentSymbol(flat.Name, flat.ContainerName, flat.Kind, flat.Tags, flat.Deprecated, flat.Location.Range, flat.Location.Range));
            }
            else if (item.Deserialize(LspJsonContext.Default.DocumentSymbol) is { } symbol)
            {
                symbols.Add(symbol);
            }
        }
        return symbols;
    }

    /// <summary>A workspace symbol answer as flat symbols; a symbol that came without a range gets an empty one at the file's start.</summary>
    public static IReadOnlyList<SymbolInformation> WorkspaceSymbols(JsonElement result)
    {
        var symbols = new List<SymbolInformation>();
        foreach (var item in Items(result))
        {
            var symbol = item.Deserialize(LspJsonContext.Default.WorkspaceSymbol);
            if (symbol is null || !symbol.Location.TryGetProperty("uri", out var uri))
            {
                continue;
            }
            var location = symbol.Location.TryGetProperty("range", out _)
                ? symbol.Location.Deserialize(LspJsonContext.Default.LspLocation)!
                : new LspLocation(uri.GetString() ?? string.Empty, new LspRange(new LspPosition(0, 0), new LspPosition(0, 0)));
            symbols.Add(new SymbolInformation(symbol.Name, symbol.Kind, symbol.Tags, null, location, symbol.ContainerName));
        }
        return symbols;
    }

    /// <summary>A code action answer as actions: a bare command of the list becomes an action with that command.</summary>
    public static IReadOnlyList<CodeAction> CodeActions(JsonElement result)
    {
        var actions = new List<CodeAction>();
        foreach (var item in Items(result))
        {
            // A bare command has a string "command"; a code action's "command", if any, is an object.
            if (item.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
            {
                var bare = item.Deserialize(LspJsonContext.Default.LspCommand)!;
                actions.Add(new CodeAction(bare.Title, Command: bare));
            }
            else if (item.Deserialize(LspJsonContext.Default.CodeAction) is { } action)
            {
                actions.Add(action);
            }
        }
        return actions;
    }

    /// <summary>A prepare rename answer as the range to rename: a range, a range with a placeholder, or null for none or for the default behavior.</summary>
    public static PrepareRenameResult? PrepareRename(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (result.TryGetProperty("start", out _))
        {
            return new PrepareRenameResult(result.Deserialize(LspJsonContext.Default.LspRange)!);
        }
        return result.TryGetProperty("range", out _) ? result.Deserialize(LspJsonContext.Default.PrepareRenameResult) : null;
    }

    /// <summary>An inlay hint's label as one string, whether the server sent it whole or in parts.</summary>
    public static string LabelText(InlayHint hint) => hint.Label.ValueKind switch
    {
        JsonValueKind.String => hint.Label.GetString() ?? string.Empty,
        JsonValueKind.Array => string.Concat(hint.Label.EnumerateArray()
            .Select(static part => part.TryGetProperty("value", out var value) ? value.GetString() : null)),
        _ => string.Empty,
    };

    static IEnumerable<JsonElement> Items(JsonElement result) => result.ValueKind switch
    {
        JsonValueKind.Array => result.EnumerateArray().Where(static item => item.ValueKind == JsonValueKind.Object),
        JsonValueKind.Object => [result],
        _ => [],
    };

    static (LspRange Insert, LspRange Replace)? RangesOf(JsonElement edit)
    {
        if (edit.TryGetProperty("insert", out var insert) && edit.TryGetProperty("replace", out var replace))
        {
            return (insert.Deserialize(LspJsonContext.Default.LspRange)!, replace.Deserialize(LspJsonContext.Default.LspRange)!);
        }
        var range = edit.TryGetProperty("range", out var found) ? found : edit.TryGetProperty("start", out _) ? edit : default;
        if (range.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var plain = range.Deserialize(LspJsonContext.Default.LspRange)!;
        return (plain, plain);
    }

    static LspLocation? ToLocation(JsonElement item) => item.TryGetProperty("targetUri", out var uri)
        ? item.TryGetProperty("targetSelectionRange", out var selection)
            ? new LspLocation(uri.GetString() ?? string.Empty, selection.Deserialize(LspJsonContext.Default.LspRange)!)
            : null
        : item.Deserialize(LspJsonContext.Default.LspLocation);

    static LspLocationLink? ToLink(JsonElement item)
    {
        if (item.TryGetProperty("targetUri", out _))
        {
            return item.Deserialize(LspJsonContext.Default.LspLocationLink);
        }
        return item.Deserialize(LspJsonContext.Default.LspLocation) is { } location
            ? new LspLocationLink(null, location.Uri, location.Range, location.Range)
            : null;
    }
}

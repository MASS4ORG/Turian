namespace Gaya.TextEditor.Lsp;

/// <summary>Supplies the server's signature help of one document to the editor.</summary>
sealed class LspSignatureHelpProvider(LspDocument document) : ISignatureHelpProvider
{
    volatile LspSignatureHelp? shown;

    /// <inheritdoc />
    public IReadOnlyList<char> TriggerCharacters => Characters(document.Features?.SignatureTriggerCharacters);

    /// <inheritdoc />
    public IReadOnlyList<char> RetriggerCharacters => Characters(document.Features?.SignatureRetriggerCharacters);

    /// <inheritdoc />
    public async Task<EditorSignatureHelp?> GetSignatureHelpAsync(TextSnapshot snapshot, int offset,
        SignatureHelpTrigger trigger, CancellationToken cancellation)
    {
        if (document.Features is not { SupportsSignatureHelp: true })
        {
            return null;
        }
        var request = new SignatureHelpParams(new TextDocumentIdentifier(document.Uri),
            LspPositions.ToPosition(snapshot.Buffer, offset), Context(snapshot.Buffer, offset, trigger));
        var answer = await document.RequestAsync(snapshot.Version, LspMethods.SignatureHelp, request, cancellation)
            .ConfigureAwait(false);
        var help = answer?.Deserialize(LspJsonContext.Default.SignatureHelp);
        shown = help is { Signatures.Count: > 0 } ? help : null;
        return shown is { } found ? Map(found) : null;
    }

    SignatureHelpContext Context(ITextBuffer buffer, int offset, SignatureHelpTrigger trigger)
    {
        var typed = offset > 0 ? buffer[offset - 1].ToString() : null;
        return trigger switch
        {
            SignatureHelpTrigger.Invoked => new SignatureHelpContext(SignatureHelpTriggerKind.Invoked),
            SignatureHelpTrigger.TriggerCharacter =>
                new SignatureHelpContext(SignatureHelpTriggerKind.TriggerCharacter, typed),
            _ => IsTriggerOrRetrigger(typed)
                ? new SignatureHelpContext(SignatureHelpTriggerKind.TriggerCharacter, typed, true, shown)
                : new SignatureHelpContext(SignatureHelpTriggerKind.ContentChange, null, true, shown),
        };
    }

    bool IsTriggerOrRetrigger(string? typed) =>
        typed is { Length: 1 } && (TriggerCharacters.Contains(typed[0]) || RetriggerCharacters.Contains(typed[0]));

    static List<char> Characters(IReadOnlyList<string>? texts) =>
        [.. (texts ?? []).Where(static text => text.Length == 1).Select(static text => text[0])];

    static EditorSignatureHelp Map(LspSignatureHelp help)
    {
        var signatures = help.Signatures.Select(MapSignature).ToList();
        var active = Math.Clamp(help.ActiveSignature ?? 0, 0, signatures.Count - 1);
        var parameter = help.Signatures[active].ActiveParameter ?? help.ActiveParameter ?? 0;
        return new EditorSignatureHelp(signatures, active, parameter);
    }

    static SignatureInfo MapSignature(SignatureInformation signature)
    {
        var parameters = new List<ParameterInfo>();
        var from = 0;
        foreach (var parameter in signature.Parameters ?? [])
        {
            var (start, length) = Locate(signature, parameter, from);
            var documentation = LspShapes.MarkupText(parameter.Documentation);
            parameters.Add(new ParameterInfo(start, length, documentation.Length == 0 ? null : documentation));
            from = start + length;
        }
        var text = LspShapes.MarkupText(signature.Documentation);
        return new SignatureInfo(signature.Label, text.Length == 0 ? null : text, parameters);
    }

    /// <summary>Where a parameter lies in its signature's label: the offsets the server gave, or the first place after
    /// the previous parameter where its text occurs.</summary>
    static (int Start, int Length) Locate(SignatureInformation signature, ParameterInformation parameter, int from)
    {
        var label = signature.Label;
        if (parameter.Label.ValueKind == JsonValueKind.Array && parameter.Label.GetArrayLength() == 2)
        {
            var start = Math.Clamp(parameter.Label[0].GetInt32(), 0, label.Length);
            return (start, Math.Clamp(parameter.Label[1].GetInt32(), start, label.Length) - start);
        }
        var text = LspShapes.ParameterLabel(signature, parameter);
        var at = text.Length == 0 ? -1 : label.IndexOf(text, Math.Min(from, label.Length), StringComparison.Ordinal);
        at = at < 0 && text.Length > 0 ? label.IndexOf(text, StringComparison.Ordinal) : at;
        return at < 0 ? (0, 0) : (at, text.Length);
    }
}

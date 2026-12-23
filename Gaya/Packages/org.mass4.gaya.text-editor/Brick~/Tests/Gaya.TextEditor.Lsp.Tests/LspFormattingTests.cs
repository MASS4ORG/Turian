namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>Formatting through the server: which request a capability allows, how its edits map, and how a stale or
/// cancelled answer ends.</summary>
public sealed class LspFormattingTests
{
    static readonly Guinevere.FormattingOptions Options = new(2, false);

    static JsonObject Capabilities(bool formatting, bool range)
    {
        var capabilities = new JsonObject { ["textDocumentSync"] = 2 };
        if (formatting)
        {
            capabilities["documentFormattingProvider"] = true;
        }
        if (range)
        {
            capabilities["documentRangeFormattingProvider"] = new JsonObject();
        }
        return capabilities;
    }

    static JsonObject At(int line, int character) => new() { ["line"] = line, ["character"] = character };

    static string Edit(int line, int start, int endLine, int end, string text) => new JsonObject
    {
        ["range"] = new JsonObject { ["start"] = At(line, start), ["end"] = At(endLine, end) },
        ["newText"] = text,
    }.ToJsonString();

    static async Task<IReadOnlyList<TextEdit>> FormatAsync(LspDocument document, TextEditorState state, int start,
        int length, CancellationToken cancellation = default) =>
        await document.Apply(LanguageServices.PlainText).Formatting!.FormatAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), start, length, Options, cancellation);

    /// <summary>The document request carries the editor's indentation and its edits map to offsets, with line breaks
    /// as the editor holds them.</summary>
    [Fact]
    public async Task ADocumentIsFormattedWithTheEditorsOptions()
    {
        await using var rig = new Rig(Capabilities(true, true), static (server, _) =>
            server.Handle(LspMethods.Formatting, static _ => JsonNode.Parse(
                $"[{Edit(0, 1, 0, 3, " ")},{Edit(1, 0, 1, 0, "x\r\ny")}]")));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a  b\nc");

        var edits = await FormatAsync(document, state, 0, state.Document.Buffer.Length, TestContext.Current.CancellationToken);

        Assert.Equal([new TextEdit(1, 2, " "), new TextEdit(5, 0, "x\ny")], edits);
        var request = Assert.Single(rig.Server.Of(LspMethods.Formatting));
        Assert.Equal(
            (2, false), (request.At("options.tabSize").GetInt32(), request.At("options.insertSpaces").GetBoolean()));
        Assert.Empty(rig.Server.Of(LspMethods.RangeFormatting));
    }

    /// <summary>A range is formatted with the range request and its positions.</summary>
    [Fact]
    public async Task ARangeIsFormattedWithTheRangeRequest()
    {
        await using var rig = new Rig(Capabilities(true, true), static (server, _) =>
            server.Handle(LspMethods.RangeFormatting, static _ => JsonNode.Parse($"[{Edit(1, 0, 1, 1, "C")}]")));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a\nc\nd");

        var edits = await FormatAsync(document, state, 2, 1, TestContext.Current.CancellationToken);

        Assert.Equal([new TextEdit(2, 1, "C")], edits);
        var range = Assert.Single(rig.Server.Of(LspMethods.RangeFormatting)).At("range");
        Assert.Equal((1, 0, 1, 1), (range.GetProperty("start").GetProperty("line").GetInt32(),
            range.GetProperty("start").GetProperty("character").GetInt32(),
            range.GetProperty("end").GetProperty("line").GetInt32(),
            range.GetProperty("end").GetProperty("character").GetInt32()));
        Assert.Empty(rig.Server.Of(LspMethods.Formatting));
    }

    /// <summary>A server that only formats ranges formats the document as one range; a server that only formats
    /// documents does not format a selection.</summary>
    [Fact]
    public async Task TheCapabilityDecidesTheRequest()
    {
        await using var rangeOnly = new Rig(Capabilities(false, true), static (server, _) =>
            server.Handle(LspMethods.RangeFormatting, static _ => JsonNode.Parse("[]")));
        await rangeOnly.StartAsync();
        var (state, document) = await rangeOnly.OpenAsync("a\nbc");
        await using var documentOnly = new Rig(Capabilities(true, false), static (server, _) =>
            server.Handle(LspMethods.Formatting, static _ => JsonNode.Parse("[]")));
        await documentOnly.StartAsync();
        var (otherState, other) = await documentOnly.OpenAsync("a\nbc");

        await FormatAsync(document, state, 0, 4, TestContext.Current.CancellationToken);
        await FormatAsync(other, otherState, 2, 1, TestContext.Current.CancellationToken);

        var end = Assert.Single(rangeOnly.Server.Of(LspMethods.RangeFormatting)).At("range.end");
        Assert.Equal((1, 2), (end.GetProperty("line").GetInt32(), end.GetProperty("character").GetInt32()));
        Assert.Empty(documentOnly.Server.Of(LspMethods.Formatting));
        Assert.Empty(documentOnly.Server.Of(LspMethods.RangeFormatting));
    }

    /// <summary>A server without formatting is not asked.</summary>
    [Fact]
    public async Task WithoutACapabilityNothingIsSent()
    {
        await using var rig = new Rig(Capabilities(false, false));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("text");

        Assert.Empty(await FormatAsync(document, state, 0, 4, TestContext.Current.CancellationToken));
        Assert.Empty(rig.Server.Of(LspMethods.Formatting));
        Assert.Empty(rig.Server.Of(LspMethods.RangeFormatting));
    }

    /// <summary>One edit outside the text voids the whole answer, and a server error or null answer gives
    /// none.</summary>
    [Fact]
    public async Task AnswersThatDoNotFitOrFailGiveNoEdits()
    {
        var answers = new Queue<Func<JsonNode?>>([
            static () => JsonNode.Parse($"[{Edit(0, 0, 0, 1, "x")},{Edit(5, 0, 5, 1, "y")}]"),
            static () => throw new JsonRpcException(JsonRpcErrorCodes.RequestFailed, "Syntax error"),
            static () => null,
        ]);
        await using var rig = new Rig(Capabilities(true, false), (server, _) =>
            server.Handle(LspMethods.Formatting, _ => answers.Dequeue()()));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("ab");

        for (var i = 0; i < 3; i++)
        {
            Assert.Empty(await FormatAsync(document, state, 0, 2, TestContext.Current.CancellationToken));
        }
    }

    /// <summary>An answer for text that changed meanwhile gives no edits, and cancelling stops the wait.</summary>
    [Fact]
    public async Task StaleAndCancelledRequestsEndWithoutEdits()
    {
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(Capabilities(true, false), (server, _) =>
            server.HandleAsync(LspMethods.Formatting, _ => answer.Task));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("ab");

        var stale = FormatAsync(document, state, 0, 2, TestContext.Current.CancellationToken);
        await rig.Server.WaitFor(LspMethods.Formatting);
        state.ApplyEdits([new TextEdit(0, 1, "changed")]);
        answer.SetResult(JsonNode.Parse($"[{Edit(0, 0, 0, 1, "x")}]"));
        Assert.Empty(await stale);

        using var cancellation = new CancellationTokenSource();
        var other = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Server.HandleAsync(LspMethods.Formatting, _ => other.Task);
        var cancelled = FormatAsync(document, state, 0, state.Document.Buffer.Length, cancellation.Token);
        await rig.Server.WaitForNth(LspMethods.Formatting, 2);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        other.SetResult(new JsonArray());
    }

    /// <summary>The editor's command formats the document through the server as one undo step.</summary>
    [Fact]
    public async Task TheFormatCommandAppliesTheServersEditsAsOneUndoStep()
    {
        await using var rig = new Rig(Capabilities(true, false), static (server, _) =>
            server.Handle(LspMethods.Formatting, static _ => JsonNode.Parse(
                $"[{Edit(0, 1, 0, 3, " ")},{Edit(0, 4, 0, 6, " ")}]")));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a  b  c");
        state.Language = document.Apply(state.Language);

        state.Execute("formatDocument");
        var clock = 0.0;
        while (state.Text != "a b c" && clock < 100)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            state.Update(clock += 0.05);
        }

        Assert.Equal("a b c", state.Text);
        Assert.Equal("Format Document", state.Document.UndoLabel);
        state.Document.Undo();
        Assert.Equal("a  b  c", state.Text);
    }
}

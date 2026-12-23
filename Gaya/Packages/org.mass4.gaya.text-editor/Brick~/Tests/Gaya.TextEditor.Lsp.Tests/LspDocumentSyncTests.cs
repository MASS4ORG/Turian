namespace Gaya.TextEditor.Lsp.Tests;

public sealed class LspDocumentSyncTests
{
    /// <summary>A language definition's synchronization follows didOpen and receives its exact text and version.</summary>
    [Fact]
    public async Task TheDocumentOpenHookFollowsTheStandardOpenNotification()
    {
        var definition = new TestDefinition
        {
            OnDocumentOpened = static (connection, document) => connection.NotifyAsync("custom/opened",
                new JsonObject { ["uri"] = document.Uri, ["text"] = document.Text, ["version"] = document.Version }),
        };
        await using var rig = new Rig(definition: definition);
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("unsaved text");
        var opened = await rig.Server.WaitFor("custom/opened");
        Assert.Equal(document.Uri, opened.At("uri").GetString());
        Assert.Equal("unsaved text", opened.At("text").GetString());
        Assert.Equal(state.Document.Version, opened.At("version").GetInt32());
        var order = rig.Server.Received.Select(static message => message.Method).ToList();
        Assert.True(order.IndexOf(LspMethods.DidOpen) < order.IndexOf("custom/opened"));
    }

    /// <summary>A failed server-specific hook is logged while later document edits still synchronize.</summary>
    [Fact]
    public async Task AFailedOpenHookDoesNotBreakSubsequentChanges()
    {
        var definition = new TestDefinition
        {
            OnDocumentOpened = static (_, _) => throw new IOException("Hook failed"),
        };
        await using var rig = new Rig(definition: definition);
        await rig.StartAsync();
        var (state, _) = await rig.OpenAsync("initial");
        state.ApplyEdits([new TextEdit(0, 1, "changed")]);
        await rig.Server.WaitFor(LspMethods.DidChange);
        Assert.True(rig.Logger.Contains("failed to synchronize"));
    }

    [Fact]
    public async Task AttachingOpensTheDocumentWithItsTextAndVersion()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("hello\nworld");

        var open = Assert.Single(rig.Server.Of(LspMethods.DidOpen));
        Assert.Equal(new Uri(Rig.FilePath).AbsoluteUri, open.At("textDocument.uri").GetString());
        Assert.Equal(document.Uri, open.At("textDocument.uri").GetString());
        Assert.Equal("plaintext", open.At("textDocument.languageId").GetString());
        Assert.Equal(state.Document.Version, open.At("textDocument.version").GetInt32());
        Assert.Equal("hello\nworld", open.At("textDocument.text").GetString());
        Assert.Equal(1, rig.Client.DocumentCount);
    }

    [Fact]
    public async Task SeveralEditsOfOneChangeAreSentLastFirstAgainstThePreviousText()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc\ndef\nghi");

        // Replaces the b, and deletes "f", the line break and "g", which spans two lines.
        state.ApplyEdits([new TextEdit(1, 1, "X"), new TextEdit(6, 3, string.Empty)]);
        var change = await rig.Server.WaitFor(LspMethods.DidChange);

        Assert.Equal(state.Document.Version, change.At("textDocument.version").GetInt32());
        Assert.Equal(2, change.At("contentChanges").GetArrayLength());
        Assert.Equal(new[] { 1, 2, 2, 1 }, Range(change.At("contentChanges.0.range")));
        Assert.Equal(string.Empty, change.At("contentChanges.0.text").GetString());
        Assert.Equal(new[] { 0, 1, 0, 2 }, Range(change.At("contentChanges.1.range")));
        Assert.Equal("X", change.At("contentChanges.1.text").GetString());
        Assert.Equal("aXc\ndehi", state.Text);
        Assert.True(document.IsOpen);
    }

    [Fact]
    public async Task PositionsCountSurrogatePairsAsTwoCharacters()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var (state, _) = await rig.OpenAsync("a😀b");

        state.ApplyEdits([new TextEdit(3, 1, "c")]);
        var change = await rig.Server.WaitFor(LspMethods.DidChange);
        Assert.Equal(new[] { 0, 3, 0, 4 }, Range(change.At("contentChanges.0.range")));
    }

    [Fact]
    public async Task AServerThatWantsWholeTextsGetsThem()
    {
        var capabilities = new JsonObject { ["textDocumentSync"] = 1 };
        await using var rig = new Rig(capabilities);
        await rig.StartAsync();
        var (state, _) = await rig.OpenAsync("abc");

        state.ApplyEdits([new TextEdit(0, 1, "X")]);
        var change = await rig.Server.WaitFor(LspMethods.DidChange);
        Assert.False(change.At("contentChanges.0").TryGetProperty("range", out _));
        Assert.Equal("Xbc", change.At("contentChanges.0.text").GetString());
    }

    [Fact]
    public async Task AnUndoWithoutAnEditListSendsTheWholeTextAndVersionsOnlyGrow()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var (state, _) = await rig.OpenAsync("abc");
        var opened = state.Document.Version;

        state.ApplyEdits([new TextEdit(0, 0, "1")]);
        state.ApplyEdits([new TextEdit(0, 0, "2")]);
        Assert.True(state.Document.Undo());
        state.Text = "reloaded";
        await rig.Server.WaitForNth(LspMethods.DidChange, 4);

        var changes = rig.Server.Of(LspMethods.DidChange);
        var versions = changes.Select(static change => change.At("textDocument.version").GetInt32()).ToList();
        Assert.Equal([opened + 1, opened + 2, opened + 3, opened + 4], versions);
        Assert.True(changes[0].At("contentChanges.0").TryGetProperty("range", out _));
        Assert.False(changes[2].At("contentChanges.0").TryGetProperty("range", out _));
        Assert.Equal("1abc", changes[2].At("contentChanges.0.text").GetString());
        Assert.Equal("reloaded", changes[3].At("contentChanges.0.text").GetString());
    }

    [Fact]
    public async Task ALineBreakInAnEditIsNormalized()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var (state, _) = await rig.OpenAsync("ab");

        state.ApplyEdits([new TextEdit(1, 0, "\r\n")]);
        var change = await rig.Server.WaitFor(LspMethods.DidChange);
        Assert.Equal("\n", change.At("contentChanges.0.text").GetString());
    }

    [Fact]
    public async Task AServerThatWantsNoChangesGetsNone()
    {
        await using var rig = new Rig(new JsonObject { ["textDocumentSync"] = 0 });
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");

        state.ApplyEdits([new TextEdit(0, 0, "x")]);
        document.Dispose();
        await rig.Server.WaitFor(LspMethods.DidClose);
        Assert.Empty(rig.Server.Of(LspMethods.DidChange));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ASaveIsSentWithTheTextOnlyWhenTheServerAskedForIt(bool includeText, bool withText)
    {
        var capabilities = new JsonObject
        {
            ["textDocumentSync"] = new JsonObject
            {
                ["change"] = 2,
                ["save"] = includeText ? new JsonObject { ["includeText"] = true } : new JsonObject(),
            },
        };
        await using var rig = new Rig(capabilities);
        await rig.StartAsync();
        var (_, document) = await rig.OpenAsync("abc");

        document.NotifySaved();
        var save = await rig.Server.WaitFor(LspMethods.DidSave);
        Assert.Equal(document.Uri, save.At("textDocument.uri").GetString());
        Assert.Equal(withText, save.Params.TryGetProperty("text", out var text) && text.GetString() == "abc");
    }

    [Fact]
    public async Task ASaveIsNotSentToAServerThatDoesNotWantIt()
    {
        var capabilities = new JsonObject { ["textDocumentSync"] = new JsonObject { ["change"] = 2 } };
        await using var rig = new Rig(capabilities);
        await rig.StartAsync();
        var (_, document) = await rig.OpenAsync("abc");

        document.NotifySaved();
        document.Dispose();
        await rig.Server.WaitFor(LspMethods.DidClose);
        Assert.Empty(rig.Server.Of(LspMethods.DidSave));
    }

    [Fact]
    public async Task DisposingClosesTheDocumentOnceAndDetachesIt()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");

        document.Dispose();
        document.Dispose();
        await document.Completion.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        // The client finished writing didClose; the server may still be reading it.
        await rig.Server.WaitFor(LspMethods.DidClose).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        state.ApplyEdits([new TextEdit(0, 0, "x")]);

        Assert.Single(rig.Server.Of(LspMethods.DidClose));
        Assert.Empty(rig.Server.Of(LspMethods.DidChange));
        Assert.Equal(0, rig.Client.DocumentCount);
        Assert.False(document.IsOpen);
    }

    [Fact]
    public async Task ASecondDocumentForTheSameFileIsRefused()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        await rig.OpenAsync("abc");

        var other = new TextEditorState("other");
        Assert.Null(LspDocument.Attach(other, Rig.FilePath, "plaintext", rig.Client, rig.Logger));
        Assert.Equal(1, rig.Client.DocumentCount);
    }

    [Fact]
    public async Task ARequestIsSentAfterTheChangeThatMadeItsVersionAndOlderOnesAreDropped()
    {
        await using var rig = new Rig(script: static (server, _) => server.Handle(LspMethods.Hover, static _ => null));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var hover = document.Apply(LanguageServices.PlainText).Hover!;

        var stale = new TextSnapshot(state.Document.Buffer, state.Document.Version);
        state.ApplyEdits([new TextEdit(0, 0, "x")]);
        var current = new TextSnapshot(state.Document.Buffer, state.Document.Version);
        Assert.Null(await hover.GetHoverAsync(stale, 0, CancellationToken.None));
        Assert.Null(await hover.GetHoverAsync(current, 0, CancellationToken.None));

        var order = rig.Server.Received.Select(static message => message.Method).ToList();
        Assert.Equal([LspMethods.DidOpen, LspMethods.DidChange, LspMethods.Hover], order.Skip(2));
        Assert.Single(rig.Server.Of(LspMethods.Hover));
    }

    [Fact]
    public async Task DocumentsAreOpenedAgainWithTheirCurrentTextAfterARestart()
    {
        await using var rig = new Rig();
        var first = await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        state.ApplyEdits([new TextEdit(3, 0, "!")]);
        await first.WaitFor(LspMethods.DidChange);

        first.Crash();
        Assert.True(await rig.Client.WaitForSessionAsync(2, TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken));
        var reopened = await rig.Transports.Started[1].Server.WaitFor(LspMethods.DidOpen);
        Assert.Equal("abc!", reopened.At("textDocument.text").GetString());
        Assert.Equal(state.Document.Version, reopened.At("textDocument.version").GetInt32());

        state.ApplyEdits([new TextEdit(0, 0, "<")]);
        var change = await rig.Transports.Started[1].Server.WaitFor(LspMethods.DidChange);
        Assert.Equal(state.Document.Version, change.At("textDocument.version").GetInt32());
        Assert.True(document.IsOpen);
    }

    [Fact]
    public async Task ADocumentAttachedBeforeTheServerIsReadyOpensWithTheLatestText()
    {
        await using var rig = new Rig();
        var state = new TextEditorState("abc");
        using var document = LspDocument.Attach(state, Rig.FilePath, "plaintext", rig.Client, rig.Logger)!;
        state.ApplyEdits([new TextEdit(0, 0, "x")]);
        Assert.False(document.IsOpen);

        var server = await rig.StartAsync();
        var open = await server.WaitFor(LspMethods.DidOpen);
        Assert.Equal("xabc", open.At("textDocument.text").GetString());
        Assert.Empty(server.Of(LspMethods.DidChange));
    }

    static int[] Range(JsonElement range) =>
    [
        range.GetProperty("start").GetProperty("line").GetInt32(),
        range.GetProperty("start").GetProperty("character").GetInt32(),
        range.GetProperty("end").GetProperty("line").GetInt32(),
        range.GetProperty("end").GetProperty("character").GetInt32(),
    ];
}

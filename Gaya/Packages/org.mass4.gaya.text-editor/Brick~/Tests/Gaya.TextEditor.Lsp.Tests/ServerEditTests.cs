namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>Edits the server asks for (<c>workspace/applyEdit</c>) and the wiring of the host and the extension:
/// what is answered, what is applied and where the user hears of a failure.</summary>
public sealed class ServerEditTests : RefactoringFixture
{
    JsonObject ApplyEditParams(string label, JsonObject edit) => new() { ["label"] = label, ["edit"] = edit };

    static async Task<JsonElement> AnswerOfAsync(FakeServer server, JsonObject parameters) =>
        await server.RequestAsync(LspMethods.ApplyEdit, parameters);

    async Task<JsonElement> RequestAsync(FakeServer server, JsonObject parameters)
    {
        var answer = AnswerOfAsync(server, parameters);
        while (!answer.IsCompleted)
        {
            Applier.Update();
            await Task.Delay(2, TestContext.Current.CancellationToken);
        }

        return await answer;
    }

    /// <summary>The server's edit is applied to the open document as a labelled undo step and to a closed file, and the
    /// answer says it was applied.</summary>
    [Fact]
    public async Task AServerEditIsAppliedAndAnswered()
    {
        Folder.Write("b.txt", "one");
        var (host, factory) = StartHost(Capabilities());
        var (open, _, server) = await AttachAsync(host, factory, "a.txt", "one");

        var answer = await RequestAsync(server, ApplyEditParams("Organize", new JsonObject
        {
            ["changes"] = new JsonObject
            {
                [UriOf("a.txt")] = new JsonArray(Edit(0, 0, 3, "two")),
                [UriOf("b.txt")] = new JsonArray(Edit(0, 0, 3, "two")),
            },
        }));

        Assert.True(answer.GetProperty("applied").GetBoolean());
        Assert.Equal("two", open.State.Text);
        Assert.Equal("two", File.ReadAllText(Folder.PathOf("b.txt")));
        Assert.Equal((1, "Organize"), (Folder.History.Steps, Folder.History.UndoLabel));
    }

    /// <summary>An edit that is refused is answered as not applied, with the reason and the failed change, and nothing
    /// changes.</summary>
    [Fact]
    public async Task ARefusedServerEditIsAnsweredWithTheReason()
    {
        Folder.Write("b.txt", "one");
        var (host, factory) = StartHost(Capabilities());
        var (open, _, server) = await AttachAsync(host, factory, "a.txt", "one");

        var answer = await RequestAsync(server, ApplyEditParams("Move", WorkspaceEditOf(
            DocumentEdit("b.txt", null, Edit(0, 0, 3, "two")),
            DocumentEdit("a.txt", open.State.Document.Version + 3, Edit(0, 0, 3, "two")))));

        Assert.False(answer.GetProperty("applied").GetBoolean());
        Assert.Contains("a.txt changed after the edit was computed", answer.GetProperty("failureReason").GetString());
        Assert.Equal(1, answer.GetProperty("failedChange").GetInt32());
        Assert.Equal("one", open.State.Text);
        Assert.Equal("one", File.ReadAllText(Folder.PathOf("b.txt")));
    }

    /// <summary>A host without an applier says it does not apply server edits, and an explicit handler wins.</summary>
    [Fact]
    public async Task WithoutAnApplierTheEditIsNotAppliedAndAHandlerTakesPrecedence()
    {
        var (host, factory) = StartHost(Capabilities(), withApplier: false);
        var (_, _, server) = await AttachAsync(host, factory, "a.txt", "one");
        var parameters = ApplyEditParams("Edit", WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "two"))));

        var refused = await AnswerOfAsync(server, parameters);
        host.ApplyEditHandler = static (_, _) => Task.FromResult(new ApplyWorkspaceEditResult(true));
        var handled = await AnswerOfAsync(server, parameters);

        Assert.False(refused.GetProperty("applied").GetBoolean());
        Assert.Equal("The editor does not apply server edits", refused.GetProperty("failureReason").GetString());
        Assert.True(handled.GetProperty("applied").GetBoolean());
    }

    /// <summary>Created files and the older and newer shapes of a workspace edit map to the editor's changes.</summary>
    [Fact]
    public async Task AServerEditCanCreateAFileAndFillIt()
    {
        var (host, factory) = StartHost(Capabilities());
        var (_, _, server) = await AttachAsync(host, factory, "a.txt", "one");

        var answer = await RequestAsync(server, ApplyEditParams("Extract", WorkspaceEditOf(
            new JsonObject { ["kind"] = "create", ["uri"] = UriOf("made.txt") },
            DocumentEdit("made.txt", null, Edit(0, 0, 0, "fresh")))));

        Assert.True(answer.GetProperty("applied").GetBoolean());
        Assert.Equal("fresh", File.ReadAllText(Folder.PathOf("made.txt")));
    }

    /// <summary>Documents that are not local files, deleted and renamed files are unsupported changes.</summary>
    [Fact]
    public void ResourceOperationsTheEditorCannotMakeAreUnsupportedChanges()
    {
        var edit = new WorkspaceEdit(DocumentChanges:
        [
            new TextDocumentEdit(new OptionalVersionedTextDocumentIdentifier("untitled:Scratch", null), []),
            new CreateFile("untitled:New"),
            new DeleteFile(UriOf("a.txt")),
            new RenameFile(UriOf("a.txt"), UriOf("b.txt")),
            new CreateFile(
                UriOf("c.txt"), JsonSerializer.SerializeToElement(new { overwrite = true, ignoreIfExists = true })),
        ]);

        var request = WorkspaceEditMapper.ToRequest(edit, "Edit");

        Assert.Equal(
            [
                "Editing a document that is not a local file", "Creating a file that is not local", "Deleting a file",
                "Renaming a file",
            ],
            request.Changes.Take(4).Cast<UnsupportedChange>().Select(static change => change.Description));
        Assert.Equal(new CreateFileChange(Folder.PathOf("c.txt"), true, true), request.Changes[4]);
    }

    /// <summary>The extension hands the document's notice and outline to the host document, and takes the outline back
    /// when it stops serving.</summary>
    [Fact]
    public async Task TheExtensionWiresTheNoticeAndTheOutline()
    {
        var (host, factory) = StartHost(Capabilities(("renameProvider", JsonValue.Create(true))), static (server, _) =>
            server.Handle(LspMethods.Rename, static _ => throw new JsonRpcException(
                JsonRpcErrorCodes.RequestFailed, "Nope")));
        var extension = new LanguageServerExtension(host);
        Folder.Write("a.txt", "one");
        var document = Folder.Open("a.txt", registry: Registry);

        var attachment = extension.Attach(document);

        Assert.NotNull(attachment);
        Assert.NotNull(document.Outline);
        await factory.WaitForLaunchAsync(1).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        var server = factory.Started[0].Server;
        await server.WaitFor(LspMethods.DidOpen);
        document.State.BeginRename();
        for (var i = 0; i < 200 && document.State.Rename is null; i++)
        {
            document.State.Update(100.0 + i);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        document.State.CommitRename("two");
        await server.WaitFor(LspMethods.Rename);
        for (var i = 0; i < 200 && document.Notice is null; i++)
        {
            extension.Update();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Equal("Rename failed: Nope", document.Notice);
        attachment.Dispose();
        Assert.Null(document.Outline);
    }
}


namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>Rename: prepare, the request, the edit across open and closed files, and every way it can fail.</summary>
public sealed class RenameTests : RefactoringFixture
{
    static (string, JsonNode) Rename(bool prepare = false) =>
        ("renameProvider", prepare ? new JsonObject { ["prepareProvider"] = true } : JsonValue.Create(true));

    /// <summary>The edit lands in the open document as one undo step and in the closed file by an atomic write that
    /// keeps its encoding mark and line breaks; undo reverts only the open one.</summary>
    [Fact]
    public async Task ARenameEditsOpenAndClosedFiles()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        Folder.Write("b.txt", [.. bom, .. "use one\r\nuse one\r\n"u8.ToArray()]);
        TextWorkspaceDocument? open = null;
        await using var rig = new Rig(Capabilities(Rename()), (server, _) =>
            server.Handle(LspMethods.Rename, _ => WorkspaceEditOf(
                DocumentEdit("a.txt", open!.State.Document.Version, Edit(0, 0, 3, "uno"), Edit(1, 4, 7, "uno")),
                DocumentEdit("b.txt", null, Edit(0, 4, 7, "uno"), Edit(1, 4, 7, "uno")))));
        await rig.StartAsync();
        (open, var lsp) = await OpenAsync(rig, "a.txt", "one\nuse one");

        await PumpAsync(lsp.RenameAsync(new RenameRequest(1, "uno")));

        var request = Assert.Single(rig.Server.Of(LspMethods.Rename));
        Assert.Equal(("uno", 0, 1), (request.At("newName").GetString(), request.At("position.line").GetInt32(),
            request.At("position.character").GetInt32()));
        Assert.Equal("uno\nuse uno", open.State.Text);
        Assert.Equal([.. bom, .. "use uno\r\nuse uno\r\n"u8.ToArray()], File.ReadAllBytes(Folder.PathOf("b.txt")));
        Assert.Empty(Leftovers());
        Assert.Equal((1, "Rename"), (Folder.History.Steps, Folder.History.UndoLabel));
        Folder.History.Undo();
        Assert.Equal("one\nuse one", open.State.Text);
        Assert.Contains("uno", File.ReadAllText(Folder.PathOf("b.txt")));
        Assert.Empty(Notices);
    }

    /// <summary>The older form of a workspace edit, edits by file, works too.</summary>
    [Fact]
    public async Task TheChangesFormOfAWorkspaceEditIsApplied()
    {
        Folder.Write("b.txt", "one");
        await using var rig = new Rig(Capabilities(Rename()), (server, _) =>
            server.Handle(LspMethods.Rename, _ => new JsonObject
            {
                ["changes"] = new JsonObject
                {
                    [UriOf("a.txt")] = new JsonArray(Edit(0, 0, 3, "uno")),
                    [UriOf("b.txt")] = new JsonArray(Edit(0, 0, 3, "uno")),
                },
            }));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");

        await PumpAsync(lsp.RenameAsync(new RenameRequest(0, "uno")));

        Assert.Equal("uno", open.State.Text);
        Assert.Equal("uno", File.ReadAllText(Folder.PathOf("b.txt")));
    }

    /// <summary>An edit made for another version of an open document changes nothing, in any file, and tells the
    /// user.</summary>
    [Fact]
    public async Task AVersionMismatchAppliesNothingAndTellsTheUser()
    {
        Folder.Write("b.txt", "one");
        TextWorkspaceDocument? open = null;
        await using var rig = new Rig(Capabilities(Rename()), (server, _) =>
            server.Handle(LspMethods.Rename, _ => WorkspaceEditOf(
                DocumentEdit("b.txt", null, Edit(0, 0, 3, "uno")),
                DocumentEdit("a.txt", open!.State.Document.Version + 7, Edit(0, 0, 3, "uno")))));
        await rig.StartAsync();
        (open, var lsp) = await OpenAsync(rig, "a.txt", "one");

        await PumpAsync(lsp.RenameAsync(new RenameRequest(0, "uno")));
        lsp.Update();

        Assert.Equal("one", open.State.Text);
        Assert.Equal("one", File.ReadAllText(Folder.PathOf("b.txt")));
        Assert.Equal(0, Folder.History.Steps);
        Assert.Contains("Rename failed: a.txt changed after the edit was computed", Assert.Single(Notices));
    }

    /// <summary>A server's error message and an answer of null reach the user, and change nothing.</summary>
    [Fact]
    public async Task AServerErrorOrANullAnswerIsShownToTheUser()
    {
        var answers = new Queue<Func<JsonNode?>>([
            static () => throw new JsonRpcException(JsonRpcErrorCodes.RequestFailed, "Cannot rename a keyword"),
            static () => null,
            static () => new JsonObject { ["documentChanges"] = "not a list" },
        ]);
        await using var rig = new Rig(Capabilities(Rename()), (server, _) =>
            server.Handle(LspMethods.Rename, _ => answers.Dequeue()()));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");

        for (var i = 0; i < 3; i++)
        {
            await PumpAsync(lsp.RenameAsync(new RenameRequest(0, "uno")));
        }
        lsp.Update();

        Assert.Equal("one", open.State.Text);
        Assert.Equal(
            [
                "Rename failed: Cannot rename a keyword", "The server could not rename this symbol.",
                "Rename failed: the server's answer was not an edit",
            ],
            Notices.Select(static notice => notice.Split(" (")[0]));
    }

    /// <summary>An edit the editor cannot make, such as renaming a file, is refused whole with its reason.</summary>
    [Fact]
    public async Task AnUnsupportedResourceOperationRefusesTheWholeEdit()
    {
        Folder.Write("b.txt", "one");
        await using var rig = new Rig(Capabilities(Rename()), (server, _) =>
            server.Handle(LspMethods.Rename, _ => WorkspaceEditOf(
                DocumentEdit("b.txt", null, Edit(0, 0, 3, "uno")),
                new JsonObject { ["kind"] = "rename", ["oldUri"] = UriOf("b.txt"), ["newUri"] = UriOf("c.txt") })));
        await rig.StartAsync();
        var (_, lsp) = await OpenAsync(rig, "a.txt", "one");

        await PumpAsync(lsp.RenameAsync(new RenameRequest(0, "uno")));
        lsp.Update();

        Assert.Equal("one", File.ReadAllText(Folder.PathOf("b.txt")));
        Assert.Equal("Rename failed: Renaming a file is not supported", Assert.Single(Notices));
    }

    /// <summary>Without the capability nothing is asked, and a document attached without an applier offers no
    /// rename.</summary>
    [Fact]
    public async Task WithoutTheCapabilityOrAnApplierNothingIsRequested()
    {
        await using var rig = new Rig(Capabilities());
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");
        var (plainState, plain) = await rig.OpenAsync("one", Folder.PathOf("p.txt"));
        await using var supported = new Rig(Capabilities(Rename()));
        await supported.StartAsync();
        var (_, bare) = await supported.OpenAsync("one", Folder.PathOf("q.txt"));

        await lsp.RenameAsync(new RenameRequest(0, "uno"));
        await bare.RenameAsync(new RenameRequest(0, "uno"));

        Assert.Empty(rig.Server.Of(LspMethods.Rename));
        Assert.Empty(supported.Server.Of(LspMethods.Rename));
        Assert.Null(plain.Apply(plainState.Language).Rename);
        Assert.NotNull(lsp.Apply(open.State.Language).Rename);
        Assert.Null(await lsp.Apply(open.State.Language).Rename!.PrepareAsync(
            new TextSnapshot(open.State.Document.Buffer, open.State.Document.Version), 0,
            TestContext.Current.CancellationToken));
    }

    /// <summary>Text that changed while the server was renaming drops the answer, and says so.</summary>
    [Fact]
    public async Task AStaleAnswerIsDroppedWithANotice()
    {
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(Capabilities(Rename()), (server, _) =>
            server.HandleAsync(LspMethods.Rename, _ => answer.Task));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");

        var pending = lsp.RenameAsync(new RenameRequest(0, "uno"));
        await rig.Server.WaitFor(LspMethods.Rename);
        open.State.ApplyEdits([new TextEdit(3, 0, "!")]);
        answer.SetResult(WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "uno"))));
        await PumpAsync(pending);
        lsp.Update();

        Assert.Equal("one!", open.State.Text);
        Assert.Equal("The text changed while the server was renaming. Rename again.", Assert.Single(Notices));
    }

    /// <summary>A newer rename cancels the one still waiting, and only the newer one's edit is applied.</summary>
    [Fact]
    public async Task ANewerRenameCancelsTheOlderOne()
    {
        var first = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        await using var rig = new Rig(Capabilities(Rename()), (server, _) =>
            server.HandleAsync(LspMethods.Rename, _ => Interlocked.Increment(ref calls) == 1
                ? first.Task
                : Task.FromResult<JsonNode?>(WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "two"))))));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");

        var older = lsp.RenameAsync(new RenameRequest(0, "uno"));
        await rig.Server.WaitFor(LspMethods.Rename);
        await PumpAsync(lsp.RenameAsync(new RenameRequest(0, "two")));
        first.SetResult(WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "uno"))));
        await PumpAsync(older);

        Assert.Equal("two", open.State.Text);
        await rig.Server.WaitFor(LspMethods.CancelRequest);
        Assert.Empty(Notices);
    }

    /// <summary>The editor's rename request reaches the server, and the box opens over what the server prepared, with
    /// its placeholder.</summary>
    [Fact]
    public async Task TheEditorAsksTheServerToPrepareAndRename()
    {
        await using var rig = new Rig(Capabilities(Rename(prepare: true)), (server, _) => server
            .Handle(LspMethods.PrepareRename, _ => new JsonObject
            {
                ["range"] = Range(0, 4, 0, 7),
                ["placeholder"] = "thing",
            })
            .Handle(LspMethods.Rename, _ => WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 4, 7, "uno")))));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "use one");
        open.State.Language = lsp.Apply(open.State.Language);
        open.State.GoTo(0, 5);

        open.State.BeginRename();
        for (var i = 0; i < 200 && open.State.Rename is null; i++)
        {
            open.State.Update(100.0 + i);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        var session = open.State.Rename!;
        Assert.Equal((4, 3, "thing"), (session.Start, session.Length, session.Placeholder));
        open.State.CommitRename("uno");
        await rig.Server.WaitFor(LspMethods.Rename);
        for (var i = 0; i < 200 && open.State.Text != "use uno"; i++)
        {
            Applier.Update();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Equal("use uno", open.State.Text);
    }

    /// <summary>What prepare may answer: a bare range, the default behavior, nothing and an error.</summary>
    [Fact]
    public async Task PrepareReadsEveryShapeOfAnswer()
    {
        var answers = new Queue<Func<JsonNode?>>([
            static () => Range(0, 4, 0, 7),
            static () => new JsonObject { ["defaultBehavior"] = true },
            static () => null,
            static () => throw new JsonRpcException(JsonRpcErrorCodes.RequestFailed, "Not a symbol"),
            static () => Range(5, 0, 5, 1),
        ]);
        await using var rig = new Rig(Capabilities(Rename(prepare: true)), (server, _) =>
            server.Handle(LspMethods.PrepareRename, _ => answers.Dequeue()()));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "use one");
        var rename = lsp.Apply(open.State.Language).Rename!;
        var snapshot = new TextSnapshot(open.State.Document.Buffer, open.State.Document.Version);
        var cancellation = TestContext.Current.CancellationToken;

        var range = await rename.PrepareAsync(snapshot, 5, cancellation);
        var word = await rename.PrepareAsync(snapshot, 5, cancellation);
        var nothing = await rename.PrepareAsync(snapshot, 5, cancellation);
        var failed = await rename.PrepareAsync(snapshot, 5, cancellation);
        var outside = await rename.PrepareAsync(snapshot, 5, cancellation);
        lsp.Update();

        Assert.Equal(new RenameTarget(4, 3, "one"), range);
        Assert.Equal(new RenameTarget(4, 3, "one"), word);
        Assert.Null(nothing);
        Assert.Null(failed);
        Assert.Null(outside);
        Assert.Equal(["This element cannot be renamed.", "Rename: Not a symbol"], Notices);
    }

    /// <summary>Without prepare support the word at the caret is the target, and no prepare request is sent.</summary>
    [Fact]
    public async Task WithoutPrepareTheWordAtTheCaretIsRenamed()
    {
        await using var rig = new Rig(Capabilities(Rename()));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "use one  ");
        var rename = lsp.Apply(open.State.Language).Rename!;
        var snapshot = new TextSnapshot(open.State.Document.Buffer, open.State.Document.Version);

        var word = await rename.PrepareAsync(snapshot, 5, TestContext.Current.CancellationToken);
        var gap = await rename.PrepareAsync(snapshot, 8, TestContext.Current.CancellationToken);

        Assert.Equal(new RenameTarget(4, 3, "one"), word);
        Assert.Null(gap);
        Assert.Empty(rig.Server.Of(LspMethods.PrepareRename));
    }

    /// <summary>A server that registers rename dynamically is honored, and its prepare option with it.</summary>
    [Fact]
    public async Task ADynamicRegistrationEnablesRename()
    {
        await using var rig = new Rig(Capabilities());
        var server = await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "use one");
        var rename = lsp.Apply(open.State.Language).Rename!;
        var snapshot = new TextSnapshot(open.State.Document.Buffer, open.State.Document.Version);
        Assert.Null(await rename.PrepareAsync(snapshot, 5, TestContext.Current.CancellationToken));

        await server.RequestAsync("client/registerCapability", new JsonObject
        {
            ["registrations"] = new JsonArray(new JsonObject
            {
                ["id"] = "r1",
                ["method"] = LspMethods.Rename,
                ["registerOptions"] = new JsonObject { ["prepareProvider"] = true },
            }),
        });
        server.Handle(LspMethods.PrepareRename, static _ => Range(0, 4, 0, 7));

        Assert.Equal(new RenameTarget(4, 3, "one"),
            await rename.PrepareAsync(snapshot, 5, TestContext.Current.CancellationToken));
        Assert.Single(server.Of(LspMethods.PrepareRename));
    }
}

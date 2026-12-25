namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>Code actions: the request and its diagnostics, the items, choosing one (resolve, edit, command) and every
/// way that can fail.</summary>
public sealed class CodeActionTests : RefactoringFixture
{
    static (string, JsonNode) Actions(bool resolve = false) =>
        ("codeActionProvider", resolve ? new JsonObject { ["resolveProvider"] = true } : JsonValue.Create(true));

    static (string, JsonNode) Commands(params string[] names) =>
        ("executeCommandProvider", new JsonObject
        {
            ["commands"] = new JsonArray([.. names.Select(static name => (JsonNode?)name)]),
        });

    static JsonObject Command(string name, params JsonNode[] arguments) => new()
    {
        ["title"] = "Run " + name,
        ["command"] = name,
        ["arguments"] = new JsonArray([.. arguments.Select(static argument => (JsonNode?)argument)]),
    };

    JsonObject ActionJson(string title, JsonNode? edit = null, JsonObject? command = null, string kind = "quickfix") =>
        new()
        {
            ["title"] = title,
            ["kind"] = kind,
            ["edit"] = edit,
            ["command"] = command,
            ["data"] = new JsonObject
            {
                ["token"] = title,
            },
        };

    static TextSnapshot Snapshot(TextEditorState state) => new(state.Document.Buffer, state.Document.Version);

    static async Task<IReadOnlyList<CodeActionItem>> ActionsAsync(
        LspDocument lsp, TextEditorState state, int start, int length,
        IReadOnlyList<TextDiagnostic>? diagnostics = null) =>
        await lsp.Apply(state.Language).CodeActions!.GetCodeActionsAsync(
            Snapshot(state), start, length, diagnostics ?? [], TestContext.Current.CancellationToken);

    /// <summary>The request carries the diagnostics that touch the range as the server sent them, with code, source
    /// and data, at the place they have now; the items carry the server's actions.</summary>
    [Fact]
    public async Task TheRequestCarriesTheDiagnosticsAndTheItemsTheActions()
    {
        await using var rig = new Rig(Capabilities(Actions()), (server, _) => server.Handle(LspMethods.CodeAction,
            _ => new JsonArray(
                ActionJson("Declare it", kind: "quickfix").With("isPreferred", true),
                ActionJson("Disabled").With("disabled", new JsonObject { ["reason"] = "No" }),
                Command("srv.bare", 1))));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "let x\nuse y");
        open.State.Language = lsp.Apply(open.State.Language);
        await rig.Server.NotifyAsync(LspMethods.PublishDiagnostics, new JsonObject
        {
            ["uri"] = UriOf("a.txt"),
            ["diagnostics"] = new JsonArray(new JsonObject
            {
                ["range"] = Range(1, 4, 1, 5),
                ["severity"] = 1,
                ["code"] = "CS0103",
                ["source"] = "csharp",
                ["message"] = "The name 'y' does not exist",
                ["data"] = new JsonObject { ["k"] = 7 },
            }),
        });
        await rig.Server.RequestAsync(LspMethods.WorkDoneProgressCreate, new JsonObject { ["token"] = 1 });
        for (var i = 0; i < 400 && open.State.Diagnostics.Count == 0; i++)
        {
            lsp.Update();
            open.State.Update(100.0 + i);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        var items = await ActionsAsync(lsp, open.State, 10, 0, open.State.Diagnostics);

        var request = Assert.Single(rig.Server.Of(LspMethods.CodeAction),
            static message => message.At("context.diagnostics").GetArrayLength() > 0);
        Assert.Equal((1, 4),
            (request.At("range.start.line").GetInt32(), request.At("range.start.character").GetInt32()));
        Assert.Equal(1, request.At("context.triggerKind").GetInt32());
        var sent = request.At("context.diagnostics.0");
        Assert.Equal(("CS0103", "csharp", 7), (sent.GetProperty("code").GetString(),
            sent.GetProperty("source").GetString(),
            sent.GetProperty("data").GetProperty("k").GetInt32()));
        Assert.Equal("The name 'y' does not exist", sent.GetProperty("message").GetString());
        Assert.Equal(["Declare it", "Run srv.bare"], items.Select(static item => item.Title));
        Assert.True(items[0].IsPreferred);
        Assert.Equal("quickfix", items[0].Kind);
        Assert.IsType<CodeAction>(items[0].Tag);
        Assert.Equal("srv.bare", ((CodeAction)items[1].Tag!).Command!.Command);
    }

    /// <summary>A diagnostic the server never sent is built from what the editor shows.</summary>
    [Fact]
    public async Task ALocalDiagnosticIsSentAsItIsShown()
    {
        await using var rig = new Rig(Capabilities(Actions()), static (server, _) =>
            server.Handle(LspMethods.CodeAction, static _ => new JsonArray()));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "abc");

        await ActionsAsync(lsp, open.State, 0, 3, [new TextDiagnostic(1, 2, EditorSeverity.Warning, "careful")]);

        var sent = rig.Server.Of(LspMethods.CodeAction)[0].At("context.diagnostics.0");
        var start = sent.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32();
        Assert.Equal((2, "careful", 1), (sent.GetProperty("severity").GetInt32(),
            sent.GetProperty("message").GetString(), start));
    }

    /// <summary>Without the capability nothing is asked, and a stale answer is dropped.</summary>
    [Fact]
    public async Task WithoutTheCapabilityOrForStaleTextThereAreNoActions()
    {
        await using var plain = new Rig(Capabilities());
        await plain.StartAsync();
        var (plainState, plainLsp) = await OpenAsync(plain, "a.txt", "abc");
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(Capabilities(Actions()), (server, _) =>
            server.HandleAsync(LspMethods.CodeAction, _ => answer.Task));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "b.txt", "abc");

        Assert.Empty(await ActionsAsync(plainLsp, plainState.State, 0, 1));
        var pending = ActionsAsync(lsp, open.State, 0, 1);
        await rig.Server.WaitFor(LspMethods.CodeAction);
        open.State.ApplyEdits([new TextEdit(0, 0, "x")]);
        answer.SetResult(new JsonArray(ActionJson("Late")));

        Assert.Empty(plain.Server.Of(LspMethods.CodeAction));
        Assert.Empty(await pending);
    }

    /// <summary>A chosen action applies its edit as one undo step with its title, then runs its command with the
    /// arguments, after the server was told of the edit.</summary>
    [Fact]
    public async Task AnActionAppliesItsEditThenRunsItsCommand()
    {
        Folder.Write("b.txt", "one");
        await using var rig = new Rig(Capabilities(Actions(), Commands("srv.after")), static (server, _) =>
            server.Handle(LspMethods.ExecuteCommand, static _ => null));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");
        var edit = WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "two")),
            DocumentEdit("b.txt", null, Edit(0, 0, 3, "two")));
        var action = new CodeAction("Rename it", "quickfix", null, true, null,
            JsonSerializer.Deserialize(edit, LspJsonContext.Default.WorkspaceEdit),
            new LspCommand("Run", "srv.after", JsonSerializer.SerializeToElement(new object[] { 1, "x" })));

        await PumpAsync(lsp.ChooseCodeActionAsync(new CodeActionItem("Rename it", Tag: action)));

        Assert.Equal("two", open.State.Text);
        Assert.Equal("two", File.ReadAllText(Folder.PathOf("b.txt")));
        Assert.Equal((1, "Rename it"), (Folder.History.Steps, Folder.History.UndoLabel));
        var command = await rig.Server.WaitFor(LspMethods.ExecuteCommand);
        Assert.Equal("srv.after", command.At("command").GetString());
        Assert.Equal((1, "x"), (command.At("arguments.0").GetInt32(), command.At("arguments.1").GetString()));
        var order = rig.Server.Received.Select(static message => message.Method).ToList();
        Assert.True(order.IndexOf(LspMethods.ExecuteCommand) > order.LastIndexOf(LspMethods.DidChange));
        Assert.Empty(Notices);
    }

    /// <summary>An action without an edit is resolved first when the server resolves, and the resolved edit and the
    /// original command are used.</summary>
    [Fact]
    public async Task ADeferredEditIsResolvedBeforeItIsApplied()
    {
        await using var rig = new Rig(Capabilities(Actions(resolve: true), Commands("srv.after")), (server, _) => server
            .Handle(LspMethods.CodeActionResolve, message => ActionJson(
                message.At("title").GetString()!, WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "two")))))
            .Handle(LspMethods.ExecuteCommand, static _ => null));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");
        var action = new CodeAction("Lazy", "quickfix", null, null, null, null,
            new LspCommand("Run", "srv.after"), JsonSerializer.SerializeToElement(new { token = "lazy" }));

        await PumpAsync(lsp.ChooseCodeActionAsync(new CodeActionItem("Lazy", Tag: action)));

        var resolve = Assert.Single(rig.Server.Of(LspMethods.CodeActionResolve));
        Assert.Equal("lazy", resolve.At("data.token").GetString());
        Assert.Equal("two", open.State.Text);
        await rig.Server.WaitFor(LspMethods.ExecuteCommand);
        Assert.Empty(Notices);
    }

    /// <summary>An action that has its edit is not resolved, and without the capability nothing is resolved at
    /// all.</summary>
    [Fact]
    public async Task ActionsWithAnEditOrWithoutResolveSupportAreNotResolved()
    {
        await using var resolving = new Rig(Capabilities(Actions(resolve: true)));
        await resolving.StartAsync();
        var (_, withEdit) = await OpenAsync(resolving, "a.txt", "one");
        await using var plain = new Rig(Capabilities(Actions()));
        await plain.StartAsync();
        var (_, withoutResolve) = await OpenAsync(plain, "b.txt", "one");
        var edit = JsonSerializer.Deserialize(
            WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "two"))), LspJsonContext.Default.WorkspaceEdit);

        await PumpAsync(withEdit.ChooseCodeActionAsync(
            new CodeActionItem("Full", Tag: new CodeAction("Full", Edit: edit))));
        await PumpAsync(withoutResolve.ChooseCodeActionAsync(
            new CodeActionItem("Bare", Tag: new CodeAction("Bare"))));

        Assert.Empty(resolving.Server.Of(LspMethods.CodeActionResolve));
        Assert.Empty(plain.Server.Of(LspMethods.CodeActionResolve));
    }

    /// <summary>A command without an edit runs alone, and a server that runs no commands is told apart from one that
    /// does: nothing is sent and the user is told.</summary>
    [Fact]
    public async Task ABareCommandRunsOnlyWhenTheServerRunsCommands()
    {
        await using var capable = new Rig(Capabilities(Actions(), Commands("srv.do")), static (server, _) =>
            server.Handle(LspMethods.ExecuteCommand, static _ => null));
        await capable.StartAsync();
        var (_, capableLsp) = await OpenAsync(capable, "a.txt", "one");
        await using var incapable = new Rig(Capabilities(Actions()));
        await incapable.StartAsync();
        var (_, incapableLsp) = await OpenAsync(incapable, "b.txt", "one");
        var item = new CodeActionItem(
            "Do", Tag: new CodeAction("Do", Command: new LspCommand("Do", "srv.do")));

        await capableLsp.ChooseCodeActionAsync(item);
        await incapableLsp.ChooseCodeActionAsync(item);
        incapableLsp.Update();

        Assert.Single(capable.Server.Of(LspMethods.ExecuteCommand));
        Assert.Empty(incapable.Server.Of(LspMethods.ExecuteCommand));
        Assert.Equal("Do: the server does not run commands.", Assert.Single(Notices));
    }

    /// <summary>A refused edit stops the action before its command, and the reason is shown; errors of resolve and of
    /// the command are shown too.</summary>
    [Fact]
    public async Task FailuresAreShownAndARefusedEditStopsTheCommand()
    {
        var capabilities = Capabilities(Actions(resolve: true), Commands("srv.fail", "srv.after"));
        await using var rig = new Rig(capabilities, static (server, _) =>
            server.Handle(LspMethods.CodeActionResolve, static _ => throw new JsonRpcException(
                JsonRpcErrorCodes.RequestFailed, "Cannot resolve"))
                .Handle(LspMethods.ExecuteCommand, static _ => throw new JsonRpcException(
                    JsonRpcErrorCodes.RequestFailed, "Command crashed")));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");
        var stale = JsonSerializer.Deserialize(WorkspaceEditOf(
            DocumentEdit("a.txt", open.State.Document.Version + 9, Edit(0, 0, 3, "two"))),
            LspJsonContext.Default.WorkspaceEdit);

        await PumpAsync(lsp.ChooseCodeActionAsync(new CodeActionItem("Lazy", Tag: new CodeAction("Lazy"))));
        await PumpAsync(lsp.ChooseCodeActionAsync(new CodeActionItem("Old", Tag: new CodeAction(
            "Old", Edit: stale, Command: new LspCommand("Run", "srv.after")))));
        await PumpAsync(lsp.ChooseCodeActionAsync(new CodeActionItem("Fail", Tag: new CodeAction(
            "Fail", Edit: new WorkspaceEdit(DocumentChanges: []), Command: new LspCommand("Run", "srv.fail")))));
        lsp.Update();

        Assert.Equal("one", open.State.Text);
        Assert.Equal(3, Notices.Count);
        Assert.Equal("Lazy failed: Cannot resolve", Notices[0]);
        Assert.StartsWith("Old: a.txt changed after the edit was computed", Notices[1]);
        Assert.Equal("Fail failed: Command crashed", Notices[2]);
        var commands = rig.Server.Of(LspMethods.ExecuteCommand);
        Assert.Equal("srv.fail", Assert.Single(commands).At("command").GetString());
    }

    /// <summary>Text that changed while the server resolved the action drops the action, and says so.</summary>
    [Fact]
    public async Task TextThatChangedWhileResolvingDropsTheAction()
    {
        var resolved = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(Capabilities(Actions(resolve: true)), (server, _) =>
            server.HandleAsync(LspMethods.CodeActionResolve, _ => resolved.Task));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");

        var pending = lsp.ChooseCodeActionAsync(new CodeActionItem("Lazy", Tag: new CodeAction("Lazy")));
        await rig.Server.WaitFor(LspMethods.CodeActionResolve);
        open.State.ApplyEdits([new TextEdit(3, 0, "!")]);
        resolved.SetResult(ActionJson("Lazy", WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "two")))));
        await PumpAsync(pending);
        lsp.Update();

        Assert.Equal("one!", open.State.Text);
        Assert.Equal("Lazy: the text changed meanwhile. Choose the action again.", Assert.Single(Notices));
    }

    /// <summary>The editor's own flow: the list opens with the server's actions and choosing one applies it.</summary>
    [Fact]
    public async Task TheEditorOpensTheActionsAndAppliesTheChosenOne()
    {
        var edit = WorkspaceEditOf(DocumentEdit("a.txt", null, Edit(0, 0, 3, "two")));
        await using var rig = new Rig(Capabilities(Actions()), (server, _) =>
            server.Handle(LspMethods.CodeAction, _ => new JsonArray(ActionJson("Make it two", edit))));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "one");
        open.State.Language = lsp.Apply(open.State.Language);

        open.State.OpenCodeActionMenu();
        for (var i = 0; i < 400 && !open.State.IsCodeActionMenuOpen; i++)
        {
            open.State.Update(100.0 + i);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(open.State.IsCodeActionMenuOpen);
        Assert.Equal(["Make it two"], open.State.CodeActions.Select(static item => item.Title));
        open.State.ChooseCodeAction(0);
        for (var i = 0; i < 400 && open.State.Text != "two"; i++)
        {
            Applier.Update();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Equal("two", open.State.Text);
        Assert.Equal("Make it two", Folder.History.UndoLabel);
    }
}

/// <summary>Small helper for building JSON in the tests.</summary>
static class JsonObjectExtensions
{
    public static JsonObject With(this JsonObject node, string name, JsonNode value)
    {
        node[name] = value;
        return node;
    }
}

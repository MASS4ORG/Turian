namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>Document symbols for the Outline and workspace symbols for the symbol search: both answer shapes, the
/// capabilities, errors and stale text.</summary>
public sealed class SymbolTests : RefactoringFixture
{
    static (string, JsonNode) Provider(string name) => (name, JsonValue.Create(true));

    static JsonObject Nested(string name, int kind, int line, int character, params JsonObject[] children) => new()
    {
        ["name"] = name,
        ["kind"] = kind,
        ["detail"] = "detail of " + name,
        ["range"] = Range(line, 0, line + 2, 0),
        ["selectionRange"] = Range(line, character, line, character + name.Length),
        ["children"] = new JsonArray([.. children.Select(static child => (JsonNode?)child)]),
    };

    static async Task<IReadOnlyList<OutlineSymbol>?> SymbolsAsync(LspDocument lsp, TextEditorState state) =>
        await lsp.Outline.GetSymbolsAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), TestContext.Current.CancellationToken);

    /// <summary>A hierarchical answer becomes a tree of symbols that reveal at their selection range.</summary>
    [Fact]
    public async Task NestedDocumentSymbolsBecomeATree()
    {
        await using var rig = new Rig(Capabilities(Provider("documentSymbolProvider")), static (server, _) =>
            server.Handle(LspMethods.DocumentSymbol, static _ => new JsonArray(
                Nested("Widget", 5, 1, 6, Nested("Draw", 6, 2, 4)), Nested("Helper", 12, 5, 0))));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "\nclass Widget\n  void Draw()\n\n\nHelper");

        var symbols = (await SymbolsAsync(lsp, open.State))!;

        var request = Assert.Single(rig.Server.Of(LspMethods.DocumentSymbol));
        Assert.Equal(UriOf("a.txt"), request.At("textDocument.uri").GetString());
        Assert.Equal(["Widget", "Helper"], symbols.Select(static symbol => symbol.Name));
        var widget = symbols[0];
        Assert.Equal(("Class", "detail of Widget", 1, 6), (widget.Kind, widget.Detail, widget.Line, widget.Character));
        var draw = Assert.Single(widget.Children);
        Assert.Equal(("Draw", "Method", 2, 4), (draw.Name, draw.Kind, draw.Line, draw.Character));
        Assert.Equal("Function", symbols[1].Kind);
    }

    /// <summary>The older flat answer becomes childless symbols placed at their location, with the container as
    /// detail.</summary>
    [Fact]
    public async Task FlatSymbolInformationBecomesAList()
    {
        await using var rig = new Rig(Capabilities(Provider("documentSymbolProvider")), (server, _) =>
            server.Handle(LspMethods.DocumentSymbol, _ => new JsonArray(new JsonObject
            {
                ["name"] = "Run",
                ["kind"] = 6,
                ["containerName"] = "Program",
                ["location"] = new JsonObject { ["uri"] = UriOf("a.txt"), ["range"] = Range(3, 2, 3, 5) },
            })));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "a.txt", "text");

        var symbols = await SymbolsAsync(lsp, open.State);

        var run = Assert.Single(symbols!);
        Assert.Equal(("Run", "Method", "Program", 3, 2), (run.Name, run.Kind, run.Detail, run.Line, run.Character));
        Assert.Empty(run.Children);
    }

    /// <summary>Without the capability nothing is asked and the outline is unavailable; an empty answer is a document
    /// without symbols; an error or a broken answer is unavailable; a stale answer is dropped.</summary>
    [Fact]
    public async Task UnavailableEmptyFailingAndStaleAnswers()
    {
        await using var absent = new Rig(Capabilities());
        await absent.StartAsync();
        var (absentOpen, absentLsp) = await OpenAsync(absent, "a.txt", "text");
        var answers = new Queue<Func<JsonNode?>>([
            static () => null,
            static () => throw new JsonRpcException(JsonRpcErrorCodes.RequestFailed, "Not ready"),
            static () => new JsonArray(new JsonObject { ["name"] = 5, ["kind"] = "x", ["range"] = 1 }),
        ]);
        await using var rig = new Rig(Capabilities(Provider("documentSymbolProvider")), (server, _) =>
            server.Handle(LspMethods.DocumentSymbol, _ => answers.Dequeue()()));
        await rig.StartAsync();
        var (open, lsp) = await OpenAsync(rig, "b.txt", "text");

        Assert.Null(await SymbolsAsync(absentLsp, absentOpen.State));
        Assert.Empty(absent.Server.Of(LspMethods.DocumentSymbol));
        Assert.Empty((await SymbolsAsync(lsp, open.State))!);
        Assert.Null(await SymbolsAsync(lsp, open.State));
        Assert.Null(await SymbolsAsync(lsp, open.State));

        var slow = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Server.HandleAsync(LspMethods.DocumentSymbol, _ => slow.Task);
        var pending = SymbolsAsync(lsp, open.State);
        await rig.Server.WaitForNth(LspMethods.DocumentSymbol, 4);
        open.State.ApplyEdits([new TextEdit(0, 0, "x")]);
        slow.SetResult(new JsonArray(Nested("Late", 5, 0, 0)));

        Assert.Null(await pending);
    }

    /// <summary>The search asks every running server that supports it, maps both answer shapes to file places and skips
    /// what is not a local file.</summary>
    [Fact]
    public async Task TheWorkspaceSymbolSearchMapsBothShapes()
    {
        var (host, factory) = StartHost(Capabilities(Provider("workspaceSymbolProvider")), static (server, _) =>
            server.Handle(LspMethods.WorkspaceSymbol, static message => new JsonArray(
                new JsonObject
                {
                    ["name"] = "Widget " + message.At("query").GetString(),
                    ["kind"] = 5,
                    ["containerName"] = "Ui",
                    ["location"] = new JsonObject
                    {
                        ["uri"] = new Uri(Path.Combine(Path.GetTempPath(), "gaya-sym", "w.cs")).AbsoluteUri,
                        ["range"] = new JsonObject
                        {
                            ["start"] = new JsonObject { ["line"] = 4, ["character"] = 2 },
                            ["end"] = new JsonObject { ["line"] = 4, ["character"] = 8 },
                        },
                    },
                },
                new JsonObject
                {
                    ["name"] = "Lazy",
                    ["kind"] = 12,
                    ["location"] = new JsonObject
                    {
                        ["uri"] = new Uri(Path.Combine(Path.GetTempPath(), "gaya-sym", "l.cs")).AbsoluteUri,
                    },
                },
                new JsonObject
                {
                    ["name"] = "Remote",
                    ["kind"] = 12,
                    ["location"] = new JsonObject { ["uri"] = "untitled:Scratch", ["range"] = Range(0, 0, 0, 1) },
                })));
        await AttachAsync(host, factory, "a.txt", "text");
        var source = new LspWorkspaceSymbolSource(host, new ListLogger());

        var items = await source.SearchAsync("Wid", TestContext.Current.CancellationToken);

        Assert.Equal(["Widget Wid", "Lazy"], items.Select(static item => item.Name));
        var widget = items[0];
        Assert.Equal(("Class", "Ui", 4, 2), (widget.Kind, widget.Container, widget.Line, widget.Character));
        Assert.Equal(Path.Combine(Path.GetTempPath(), "gaya-sym", "w.cs"), widget.Path);
        Assert.Equal((0, 0), (items[1].Line, items[1].Character));
    }

    /// <summary>Without a supporting server, or when it fails, the search finds nothing and asks nobody.</summary>
    [Fact]
    public async Task TheSearchFindsNothingWithoutSupportOrAfterAnError()
    {
        var (plain, plainFactory) = StartHost(Capabilities());
        await AttachAsync(plain, plainFactory, "a.txt", "text");
        var (failing, failingFactory) = StartHost(Capabilities(Provider("workspaceSymbolProvider")),
            static (server, _) => server.Handle(LspMethods.WorkspaceSymbol,
                static _ => throw new JsonRpcException(JsonRpcErrorCodes.RequestFailed, "Indexing")));
        await AttachAsync(failing, failingFactory, "b.txt", "text");
        await using var idle = new LanguageServerHost(
            new TestCatalog(), new TestWorkspace(), new ListLogger(), plainFactory);
        var cancellation = TestContext.Current.CancellationToken;

        Assert.Empty(await new LspWorkspaceSymbolSource(plain, new ListLogger()).SearchAsync("a", cancellation));
        Assert.Empty(await new LspWorkspaceSymbolSource(failing, new ListLogger()).SearchAsync("a", cancellation));
        Assert.Empty(await new LspWorkspaceSymbolSource(idle, new ListLogger()).SearchAsync("a", cancellation));

        Assert.Empty(plainFactory.Started[0].Server.Of(LspMethods.WorkspaceSymbol));
        Assert.Single(failingFactory.Started[0].Server.Of(LspMethods.WorkspaceSymbol));
    }
}

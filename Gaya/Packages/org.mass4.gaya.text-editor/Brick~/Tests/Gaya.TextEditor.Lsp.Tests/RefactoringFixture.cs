using System.Diagnostics;
using Gaya.TextEditor.Tests;

namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>What the rename, code action and symbol tests share: a folder of real files, the open documents' registry,
/// the edit applier the UI thread would pump, the JSON the servers answer with and a host that starts fake
/// servers.</summary>
public abstract class RefactoringFixture : IAsyncDisposable
{
    readonly List<LanguageServerHost> hosts = [];
    readonly List<FakeTransportFactory> transports = [];

    protected RefactoringFixture() => Applier = new WorkspaceEditApplier(Registry);

    protected TestFolder Folder { get; } = new();

    protected OpenTextDocuments Registry { get; } = new();

    protected WorkspaceEditApplier Applier { get; }

    protected List<string> Notices { get; } = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var host in hosts)
        {
            await host.DisposeAsync();
        }

        foreach (var (server, _) in transports.SelectMany(static factory => factory.Started))
        {
            await server.DisposeAsync();
        }

        Folder.Dispose();
    }

    protected static JsonObject Capabilities(params (string Name, JsonNode Value)[] providers)
    {
        var capabilities = new JsonObject { ["textDocumentSync"] = 2 };
        foreach (var (name, value) in providers)
        {
            capabilities[name] = value;
        }

        return capabilities;
    }

    protected static JsonObject At(int line, int character) => new() { ["line"] = line, ["character"] = character };

    protected static JsonObject Range(int line, int start, int endLine, int end) =>
        new() { ["start"] = At(line, start), ["end"] = At(endLine, end) };

    protected static JsonObject Edit(int line, int start, int end, string text) =>
        new() { ["range"] = Range(line, start, line, end), ["newText"] = text };

    protected string UriOf(string name) => new Uri(Folder.PathOf(name)).AbsoluteUri;

    protected JsonObject DocumentEdit(string name, int? version, params JsonObject[] edits) => new()
    {
        ["textDocument"] = new JsonObject { ["uri"] = UriOf(name), ["version"] = version },
        ["edits"] = new JsonArray([.. edits.Select(static edit => (JsonNode?)edit)]),
    };

    protected static JsonObject WorkspaceEditOf(params JsonObject[] changes) =>
        new() { ["documentChanges"] = new JsonArray([.. changes.Select(static change => (JsonNode?)change)]) };

    /// <summary>Opens a file as the editor does and attaches it to the server with the applier and notices.</summary>
    protected async Task<(TextWorkspaceDocument Document, LspDocument Lsp)> OpenAsync(Rig rig, string name, string text)
    {
        Folder.Write(name, text);
        var document = Folder.Open(name, registry: Registry);
        var (_, lsp) = await rig.OpenAsync(
            text, Folder.PathOf(name), applier: Applier, notice: Notices.Add, existing: document.State);
        return (document, lsp);
    }

    /// <summary>Starts a host over a catalog with one definition for <c>.txt</c> files whose fake server announces
    /// the capabilities, and hands out the applier of the fixture.</summary>
    protected (LanguageServerHost Host, FakeTransportFactory Transports) StartHost(
        JsonObject capabilities, Action<FakeServer, int>? script = null, bool withApplier = true,
        params (string Id, string Extension)[] more)
    {
        var catalog = new TestCatalog();
        catalog.Register(new TestDefinition("txt", ".txt"));
        foreach (var (id, extension) in more)
        {
            catalog.Register(new TestDefinition(id, extension));
        }

        var factory = new FakeTransportFactory(launch =>
        {
            var server = new FakeServer(capabilities);
            script?.Invoke(server, launch);
            return server;
        });
        var host = new LanguageServerHost(catalog, new TestWorkspace(), new ListLogger(), factory, Rig.FastOptions())
        {
            EditApplier = withApplier ? Applier : null,
        };
        hosts.Add(host);
        transports.Add(factory);
        return (host, factory);
    }

    /// <summary>Opens a file and attaches it through the host, as the language server extension does.</summary>
    protected async Task<(TextWorkspaceDocument Document, LspDocument Lsp, FakeServer Server)> AttachAsync(
        LanguageServerHost host, FakeTransportFactory factory, string name, string text)
    {
        Folder.Write(name, text);
        var document = Folder.Open(name, registry: Registry);
        var lsp = host.Attach(document.State, Folder.PathOf(name), "plaintext", Notices.Add)
            ?? throw new InvalidOperationException("The host did not attach the document");
        await factory.WaitForLaunchAsync(1).WaitAsync(FakeServer.Patience);
        var server = factory.Started[0].Server;
        await server.WaitFor(LspMethods.DidOpen);
        return (document, lsp, server);
    }

    /// <summary>Runs the UI thread's pump until a task that waits for it is done.</summary>
    protected async Task PumpAsync(Task task)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            Applier.Update();
            Assert.True(watch.Elapsed < FakeServer.Patience, "The task never finished.");
            await Task.Delay(2, TestContext.Current.CancellationToken);
        }

        await task;
    }

    /// <summary>The temporary files an unfinished atomic write would leave in the folder.</summary>
    protected string[] Leftovers() => [.. Directory.GetFiles(Folder.Root, "*.tmp", SearchOption.AllDirectories)];
}

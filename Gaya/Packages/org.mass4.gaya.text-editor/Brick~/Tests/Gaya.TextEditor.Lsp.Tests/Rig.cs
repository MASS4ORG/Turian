namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>A client, its definition and workspace, and a fake server behind it, wired as a host would.</summary>
public sealed class Rig : IAsyncDisposable
{
    public static readonly string FilePath = Path.Combine(Path.GetTempPath(), "gaya-lsp-root", "a.txt");

    readonly List<LspDocument> documents = [];

    public Rig(JsonNode? capabilities = null, Action<FakeServer, int>? script = null,
        LanguageClientOptions? options = null, TestDefinition? definition = null)
    {
        Definition = definition ?? new TestDefinition();
        Transports = new FakeTransportFactory(launch =>
        {
            var server = new FakeServer(capabilities ?? Full());
            script?.Invoke(server, launch);
            return server;
        });
        Client = new LanguageClient(Definition, Workspace, Logger, Transports, options ?? FastOptions());
    }

    public TestWorkspace Workspace { get; } = new();

    public TestDefinition Definition { get; }

    public ListLogger Logger { get; } = new();

    public FakeTransportFactory Transports { get; }

    public LanguageClient Client { get; }

    public FakeServer Server => Transports.Started[0].Server;

    public static LanguageClientOptions FastOptions() => new()
    {
        InitializeTimeout = TimeSpan.FromSeconds(20),
        ShutdownTimeout = TimeSpan.FromSeconds(5),
        ExitTimeout = TimeSpan.FromSeconds(5),
        InitialBackoff = TimeSpan.FromMilliseconds(5),
        MaxBackoff = TimeSpan.FromMilliseconds(40),
    };

    /// <summary>Capabilities of a server that syncs incrementally and serves completion, hover and signature
    /// help.</summary>
    public static JsonObject Full() => new()
    {
        ["textDocumentSync"] = new JsonObject
        {
            ["openClose"] = true,
            ["change"] = 2,
            ["save"] = new JsonObject { ["includeText"] = true },
        },
        ["completionProvider"] = new JsonObject
        {
            ["triggerCharacters"] = new JsonArray(".", ":"),
            ["resolveProvider"] = true,
        },
        ["hoverProvider"] = true,
        ["signatureHelpProvider"] = new JsonObject
        {
            ["triggerCharacters"] = new JsonArray("("),
            ["retriggerCharacters"] = new JsonArray(","),
        },
    };

    /// <summary>Starts the client and waits until the server is initialized.</summary>
    public async Task<FakeServer> StartAsync()
    {
        Client.Start();
        Assert.True(await Client.WaitForSessionAsync().WaitAsync(FakeServer.Patience));
        return Server;
    }

    /// <summary>Binds an editor holding <paramref name="text"/> to the client and waits until the server has the
    /// document.</summary>
    public async Task<(TextEditorState State, LspDocument Document)> OpenAsync(string text, string? path = null,
        NavigationTargets? navigation = null, IWorkspaceEditApplier? applier = null, Action<string>? notice = null,
        TextEditorState? existing = null)
    {
        var state = existing ?? new TextEditorState(text);
        var document = LspDocument.Attach(
                state, path ?? FilePath, "plaintext", Client, Logger, navigation, applier, notice)
            ?? throw new InvalidOperationException("The document was already attached");
        documents.Add(document);
        await Server.WaitFor(LspMethods.DidOpen, message => message.At("textDocument.uri").GetString() == document.Uri);
        return (state, document);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var document in documents)
        {
            document.Dispose();
        }
        await Client.DisposeAsync();
        foreach (var (server, _) in Transports.Started)
        {
            await server.DisposeAsync();
        }
    }
}

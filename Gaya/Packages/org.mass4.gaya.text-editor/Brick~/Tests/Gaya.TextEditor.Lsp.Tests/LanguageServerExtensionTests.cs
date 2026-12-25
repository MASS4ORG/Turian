namespace Gaya.TextEditor.Lsp.Tests;

public sealed class LanguageServerExtensionTests : IAsyncDisposable
{
    readonly TestCatalog catalog = new();
    readonly FakeTransportFactory transports = new(static _ => new FakeServer(Rig.Full()));
    readonly LanguageServerHost host;
    readonly LanguageServerExtension extension;

    public LanguageServerExtensionTests()
    {
        catalog.Register(new TestDefinition("txt", ".txt"));
        host = new LanguageServerHost(catalog, new TestWorkspace(), new ListLogger(), transports, Rig.FastOptions());
        extension = new LanguageServerExtension(host);
    }

    public async ValueTask DisposeAsync()
    {
        await host.DisposeAsync();
        foreach (var (server, _) in transports.Started)
        {
            await server.DisposeAsync();
        }
    }

    [Fact]
    public void ADocumentNoServerServesKeepsItsProviders()
    {
        var document = new HostDocument("x", "a.unknown");
        var before = document.State.Language;

        Assert.Null(extension.Attach(document));
        Assert.Same(before, document.State.Language);
    }

    [Fact]
    public async Task AServedDocumentUsesTheServerUntilItCloses()
    {
        var document = new HostDocument("hello", "a.txt");
        var before = document.State.Language;

        var attachment = extension.Attach(document);

        Assert.NotNull(attachment);
        Assert.IsType<LspCompletionProvider>(document.State.Language.Completion);
        var server = await StartedServer();
        await server.WaitFor(LspMethods.DidOpen);

        document.RaiseSaved();
        var saved = await server.WaitFor(LspMethods.DidSave);
        Assert.Equal("hello", saved.At("text").GetString());

        extension.Update();
        attachment.Dispose();
        attachment.Dispose();

        await server.WaitFor(LspMethods.DidClose);
        Assert.Same(before, document.State.Language);
        document.RaiseSaved();
        Assert.Single(server.Of(LspMethods.DidSave));
    }

    async Task<FakeServer> StartedServer()
    {
        await transports.WaitForLaunchAsync(1).WaitAsync(FakeServer.Patience);
        return transports.Started[0].Server;
    }

    sealed class HostDocument(string text, string fileName) : ITextDocumentHost
    {
        public string Id => SourcePath;

        public string SourcePath { get; } = Path.Combine(Path.GetTempPath(), "gaya-lsp-root", fileName);

        public string LanguageId => "plaintext";

        public TextEditorState State { get; } = new(text);

        public bool IsReadOnly => false;

        public event Action? Saved;

        public void RaiseSaved() => Saved?.Invoke();
    }
}

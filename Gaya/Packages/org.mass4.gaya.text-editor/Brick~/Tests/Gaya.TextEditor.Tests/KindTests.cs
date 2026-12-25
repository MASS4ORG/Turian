using Microsoft.Extensions.Logging;

namespace Gaya.TextEditor.Tests;

public sealed class KindTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly OpenTextDocuments registry = new();
    readonly CapturingLogger logger = new();

    public void Dispose() => folder.Dispose();

    TextDocumentKind CreateKind(params ITextDocumentExtension[] extensions) =>
        new(folder.Preferences, registry, extensions, logger);

    [Fact]
    public void DescribesItself()
    {
        var kind = CreateKind();

        Assert.Equal("gaya.text", kind.Id);
        Assert.Equal("Text", kind.Title);
    }

    [Theory]
    [InlineData("a.txt", "plain\ttext\r\n\f\v\b\u001b[0m")]
    [InlineData("noextension", "text")]
    [InlineData("a.unknown", "text")]
    [InlineData("empty.png", "")]
    public void OpensEveryFileThatHoldsText(string name, string content) =>
        Assert.True(CreateKind().CanOpen(folder.Write(name, content)));

    [Theory]
    [InlineData(new byte[] { (byte)'a', 0 })]
    [InlineData(new byte[] { 1, 2, 3 })]
    [InlineData(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a })]
    public void LeavesBinaryContentAlone(byte[] content) =>
        Assert.False(CreateKind().CanOpen(folder.Write("a.txt", content)));

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public void ReadsTheStartOfAMarkedFileInItsEncoding(string name)
    {
        var encoding = Encoding.GetEncoding(name);

        // Long enough to cut the probe in the middle of a character.
        byte[] content =
            [.. encoding.Preamble, .. encoding.GetBytes(string.Concat(Enumerable.Repeat("€😀", 3_000)))];

        Assert.True(CreateKind().CanOpen(folder.Write("a.bin", content)));
    }

    [Fact]
    public void JudgesOnlyTheStartOfAFile() =>
        Assert.True(CreateKind().CanOpen(folder.Write("a.log", new string('a', 8_000) + "\0")));

    [Theory]
    [InlineData("code.cs", true)]
    [InlineData("missing.png", false)]
    [InlineData("gone/code.cs", true)]
    public void JudgesAFileThatDoesNotExistByItsName(string name, bool expected) =>
        Assert.Equal(expected, CreateKind().CanOpen(folder.PathOf(name)));

    [Fact]
    public void LeavesFoldersAndUnreadableFilesAlone()
    {
        var path = folder.Write("locked.txt", "text");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.False(CreateKind().CanOpen(path));
        Assert.False(CreateKind().CanOpen(folder.Root));
    }

    [Fact]
    public void StandsBackForDedicatedEditors() => Assert.True(CreateKind().IsFallback);

    [Fact]
    public void OpensADocumentThePanelsCanFind()
    {
        folder.Write("a.txt", "hello");
        var kind = CreateKind();

        var document = kind.Open(new DocumentOpenContext(folder.PathOf("a.txt"), "doc-1", false, folder.History));

        Assert.IsType<TextWorkspaceDocument>(document);
        Assert.Same(document, registry.Find("doc-1"));
        document.Dispose();
        Assert.Null(registry.Find("doc-1"));
    }

    [Fact]
    public void LetsAnExtensionServeADocumentUntilItCloses()
    {
        folder.Write("a.cs", "class A;");
        var extension = new RecordingExtension();
        var kind = CreateKind(extension);

        var document = (TextWorkspaceDocument)kind.Open(
            new DocumentOpenContext(folder.PathOf("a.cs"), "doc-1", true, folder.History));

        var host = Assert.Single(extension.Hosts);
        Assert.Equal("doc-1", host.Id);
        Assert.Equal(folder.PathOf("a.cs"), host.SourcePath);
        Assert.Equal("csharp", host.LanguageId);
        Assert.Same(document.State, host.State);
        Assert.True(host.IsReadOnly);
        Assert.False(extension.Served.Disposed);

        document.Dispose();
        Assert.True(extension.Served.Disposed);
    }

    [Fact]
    public void TellsAnExtensionWhenTheDocumentWasSaved()
    {
        folder.Write("a.txt", "a");
        var extension = new RecordingExtension();
        var document = (TextWorkspaceDocument)CreateKind(extension).Open(
            new DocumentOpenContext(folder.PathOf("a.txt"), "doc-1", false, folder.History));
        var saves = 0;
        extension.Hosts[0].Saved += () => saves++;
        extension.Hosts[0].Saved += () => throw new InvalidOperationException("a failing listener");

        document.Save();
        Assert.Equal(0, saves);

        TestFolder.TypeAtEnd(document, "b");
        var result = document.Save();

        Assert.True(result.Succeeded);
        Assert.Equal(1, saves);
        Assert.Contains(logger.Entries, entry => entry.Contains("failed after it was saved"));
    }

    [Fact]
    public void OpensTheDocumentWhenAnExtensionThrowsAndServesItWithTheOthers()
    {
        folder.Write("a.txt", "a");
        var healthy = new RecordingExtension();
        var declining = new DecliningExtension();
        var kind = CreateKind(new ThrowingExtension(), declining, healthy);

        var document = kind.Open(new DocumentOpenContext(folder.PathOf("a.txt"), "doc-1", false, folder.History));

        Assert.Same(document, registry.Find("doc-1"));
        Assert.Single(healthy.Hosts);
        Assert.Equal(1, declining.Asked);
        Assert.Contains(logger.Entries, static entry => entry.Contains("ThrowingExtension"));
    }

    [Fact]
    public void KeepsClosingWhenAServiceFailsToStop()
    {
        folder.Write("a.txt", "a");
        var healthy = new RecordingExtension();
        var kind = CreateKind(new FailingToStopExtension(), healthy);
        var document = kind.Open(new DocumentOpenContext(folder.PathOf("a.txt"), "doc-1", false, folder.History));

        document.Dispose();

        Assert.True(healthy.Served.Disposed);
        Assert.Contains(logger.Entries, static entry => entry.Contains("failed to close"));
    }

    [Fact]
    public void ReleasesAServiceHandedOverAfterTheDocumentClosed()
    {
        folder.Write("a.txt", "a");
        var document = folder.Open("a.txt");
        document.Dispose();
        var late = new Served();

        document.Own(late);

        Assert.True(late.Disposed);
    }

    sealed class Served : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    sealed class RecordingExtension : ITextDocumentExtension
    {
        public List<ITextDocumentHost> Hosts { get; } = [];

        public Served Served { get; } = new();

        public IDisposable? Attach(ITextDocumentHost document)
        {
            Hosts.Add(document);
            return Served;
        }
    }

    sealed class DecliningExtension : ITextDocumentExtension
    {
        public int Asked { get; private set; }

        public IDisposable? Attach(ITextDocumentHost document)
        {
            Asked++;
            return null;
        }
    }

    sealed class ThrowingExtension : ITextDocumentExtension
    {
        public IDisposable? Attach(ITextDocumentHost document) => throw new InvalidOperationException("no server");
    }

    sealed class FailingToStopExtension : ITextDocumentExtension
    {
        public IDisposable? Attach(ITextDocumentHost document) => new FailingToStop();

        sealed class FailingToStop : IDisposable
        {
            public void Dispose() => throw new InvalidOperationException("stuck");
        }
    }

    sealed class CapturingLogger : ILogger<TextDocumentKind>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add(formatter(state, exception));
    }
}

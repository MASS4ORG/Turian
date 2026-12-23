using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Tests;

/// <summary>A search tab over a temporary folder.</summary>
sealed class TestSearch : IDisposable
{
    public TestSearch(IWorkspaceFiles? listing = null)
    {
        var workspace = Substitute.For<IWorkspaceContext>();
        workspace.RootPath.Returns(_ => Root);
        Root = Folder.Root;
        Document = new SearchDocument(SearchDocument.IdPrefix + "files", Folder.History, Folder.Preferences, Registry,
            workspace, listing, NullLogger.Instance, Notifications);
    }

    public TestFolder Folder { get; } = new();

    public FakeNotifications Notifications { get; } = new();

    public OpenTextDocuments Registry { get; } = new();

    public SearchDocument Document { get; }

    public string? Root { get; set; }

    public string[] Names => [.. Document.Files.Select(file => Path.GetRelativePath(Folder.Root, file.Path))];

    public SearchFile File(string name) => Document.Files.Single(file => file.Path == Folder.PathOf(name));

    /// <summary>Searches and waits for the answer.</summary>
    public void Find(string text) => Find(new SearchQuery(text));

    public void Find(SearchQuery query)
    {
        Document.Query = query;
        Document.Start();
        Wait();
    }

    public void Wait()
    {
        var watch = Stopwatch.StartNew();
        while (Document.IsWaiting && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Document.Update();
            Thread.Sleep(1);
        }

        Assert.False(Document.IsWaiting);
    }

    public void Dispose()
    {
        Document.Dispose();
        Folder.Dispose();
    }
}

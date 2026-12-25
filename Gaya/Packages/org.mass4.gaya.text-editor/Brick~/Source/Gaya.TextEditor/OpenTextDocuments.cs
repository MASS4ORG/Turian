using System.Collections.Concurrent;

namespace Gaya.TextEditor;

/// <summary>The text documents that are open, so the panel of a document can find it by its id.</summary>
public sealed class OpenTextDocuments
{
    readonly ConcurrentDictionary<string, TextWorkspaceDocument> documents = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, DiffDocument> diffs = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, SearchDocument> searches = new(StringComparer.Ordinal);

    /// <summary>The number of open documents.</summary>
    public int Count => documents.Count;

    /// <summary>The documents that are open now, in no particular order.</summary>
    public IReadOnlyList<TextWorkspaceDocument> All =>
        [.. documents.Values.Where(static document => !document.IsDisposed)];

    /// <summary>Finds an open document.</summary>
    /// <param name="id">The id of the workspace document.</param>
    /// <returns>The document, or null when none is open under the id.</returns>
    public TextWorkspaceDocument? Find(string id) => documents.GetValueOrDefault(id);

    /// <summary>Finds an open document by the file it shows.</summary>
    /// <param name="path">The path of the file; compared as the file system does.</param>
    /// <returns>The document, or null when none shows the file.</returns>
    public TextWorkspaceDocument? FindByPath(string path) =>
        documents.Values.FirstOrDefault(
            document => !document.IsDisposed && SourcePaths.Same(document.SourcePath, path));

    /// <summary>Finds the editor whose text a comparison of a file shows, other than the comparison's own.</summary>
    internal TextWorkspaceDocument? FindShared(string path, TextWorkspaceDocument? own) =>
        documents.Values.FirstOrDefault(document => !ReferenceEquals(document, own) && !document.IsDisposed
            && SourcePaths.Same(document.SourcePath, path));

    /// <summary>Finds an open comparison.</summary>
    /// <param name="id">The id of the workspace document.</param>
    /// <returns>The comparison, or null when none is open under the id.</returns>
    public DiffDocument? FindDiff(string id) => diffs.GetValueOrDefault(id);

    /// <summary>Finds an open search tab by the id of the workspace document, or null.</summary>
    internal SearchDocument? FindSearch(string id) => searches.GetValueOrDefault(id);

    /// <summary>
    /// Tells the comparisons and searches that a file's own editor opened, whose text they show from then on.
    /// </summary>
    internal void Share(string path)
    {
        foreach (var search in searches.Values)
        {
            search.Follow(path);
        }

        foreach (var diff in diffs.Values)
        {
            diff.FollowFile();
        }
    }

    internal void Add(TextWorkspaceDocument document) => documents[document.Id] = document;

    internal void Add(DiffDocument document) => diffs[document.Id] = document;

    internal void Add(SearchDocument document) => searches[document.Id] = document;

    // A document that was replaced under its id must not remove its successor.
    internal void Remove(TextWorkspaceDocument document) =>
        documents.TryRemove(new KeyValuePair<string, TextWorkspaceDocument>(document.Id, document));

    internal void Remove(DiffDocument document) =>
        diffs.TryRemove(new KeyValuePair<string, DiffDocument>(document.Id, document));

    internal void Remove(SearchDocument document) =>
        searches.TryRemove(new KeyValuePair<string, SearchDocument>(document.Id, document));
}

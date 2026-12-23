using System.Diagnostics;

namespace Gaya.TextEditor;

/// <summary>One symbol of a document: a class, a method, a field.</summary>
/// <param name="Name">The symbol's name.</param>
/// <param name="Kind">What it is, such as <c>Class</c> or <c>Method</c>.</param>
/// <param name="Detail">More about it, such as its signature; may be empty.</param>
/// <param name="Line">The zero-based line to reveal when it is chosen.</param>
/// <param name="Character">The zero-based character to reveal.</param>
/// <param name="Children">The symbols inside it.</param>
public sealed record OutlineSymbol(
    string Name, string Kind, string Detail, int Line, int Character, IReadOnlyList<OutlineSymbol> Children);

/// <summary>Lists the symbols of a document, such as a language server's answer to a symbols request.</summary>
public interface IOutlineProvider
{
    /// <summary>The symbols of a snapshot as a tree.</summary>
    /// <param name="snapshot">The text to list.</param>
    /// <param name="cancellation">Cancelled when a newer request replaces this one.</param>
    /// <returns>The symbols, empty for a text that has none; null when the provider cannot list them now.</returns>
    Task<IReadOnlyList<OutlineSymbol>?> GetSymbolsAsync(TextSnapshot snapshot, CancellationToken cancellation);
}

/// <summary>What the Outline panel can say about the active document.</summary>
public enum OutlineState
{
    /// <summary>No text document is active.</summary>
    NoDocument,

    /// <summary>Nothing lists symbols for the document, or not yet.</summary>
    Unavailable,

    /// <summary>The first list is on its way.</summary>
    Loading,

    /// <summary>The symbols are known, possibly none.</summary>
    Ready,
}

/// <summary>
/// The symbols of the active text document: it asks the document's provider when the document becomes active and again
/// once the text settled after an edit, and a newer request replaces an older one. Call <see cref="Update"/> on the UI
/// thread each frame; answers are taken in there as well.
/// </summary>
/// <param name="active">Finds the active text document, or null when none is.</param>
public sealed class OutlineModel(Func<TextWorkspaceDocument?> active)
{
    static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);

    volatile Completion? completed;
    IReadOnlyList<OutlineSymbol> symbols = [];
    CancellationTokenSource? running;
    TextWorkspaceDocument? shown;
    int observedVersion = -1;
    int requestedVersion = -1;
    long changedAt;
    long retryAt;
    Task request = Task.CompletedTask;
    OutlineState state = OutlineState.NoDocument;

    sealed record Completion(
        CancellationTokenSource Source, TextWorkspaceDocument Document, IReadOnlyList<OutlineSymbol>? Symbols);

    /// <summary>How long the text must stay unchanged before the symbols are asked for again.</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>The document whose symbols are shown, or null.</summary>
    public TextWorkspaceDocument? Document => shown;

    /// <summary>What the panel can say about the document.</summary>
    public OutlineState State => state;

    /// <summary>The symbols last listed for the document, outermost first.</summary>
    public IReadOnlyList<OutlineSymbol> Symbols => symbols;

    /// <summary>Completes once the request in flight has finished; <see cref="Update"/> takes in its answer.</summary>
    public Task Idle => request;

    /// <summary>Follows the active document, takes in the answer that arrived and starts a request when the text
    /// settled.</summary>
    public void Update()
    {
        var document = active();
        if (!ReferenceEquals(document, shown))
        {
            Follow(document);
        }

        Take();
        if (document is not { IsDisposed: false })
        {
            return;
        }

        var version = document.State.Document.Version;
        if (version != observedVersion)
        {
            observedVersion = version;
            changedAt = Stopwatch.GetTimestamp();
        }

        var wait = requestedVersion < 0 ? TimeSpan.Zero : Debounce;
        if (version != requestedVersion && Stopwatch.GetElapsedTime(changedAt) >= wait
            && Stopwatch.GetTimestamp() >= retryAt)
        {
            Start(document, version);
        }
    }

    /// <summary>Moves the editor of the document to a symbol.</summary>
    /// <param name="symbol">The symbol to reveal.</param>
    public void Reveal(OutlineSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        if (shown is { IsDisposed: false } document)
        {
            document.Reveal(symbol.Line + 1, symbol.Character + 1);
        }
    }

    void Follow(TextWorkspaceDocument? document)
    {
        running?.Cancel();
        running = null;
        shown = document;
        symbols = [];
        observedVersion = -1;
        requestedVersion = -1;
        retryAt = 0;
        request = Task.CompletedTask;
        state = document is null ? OutlineState.NoDocument : OutlineState.Loading;
    }

    void Start(TextWorkspaceDocument document, int version)
    {
        requestedVersion = version;
        if (document.Outline is not { } provider)
        {
            state = OutlineState.Unavailable;
            return;
        }

        running?.Cancel();
        var source = new CancellationTokenSource();
        running = source;
        var snapshot = new TextSnapshot(document.State.Document.Buffer, version);
        request = Run(provider, snapshot, document, source);
    }

    async Task Run(IOutlineProvider provider, TextSnapshot snapshot, TextWorkspaceDocument document,
        CancellationTokenSource source)
    {
        IReadOnlyList<OutlineSymbol>? listed;
        try
        {
            listed = await provider.GetSymbolsAsync(snapshot, source.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A provider that fails has nothing to list; the panel asks again after a pause.
            listed = null;
        }

        // A request that was replaced must not overwrite the answer of the one that replaced it.
        if (!source.IsCancellationRequested)
        {
            completed = new Completion(source, document, listed);
        }
    }

    // Takes in the answer that arrived since the last frame, unless a newer request or another document replaced it.
    void Take()
    {
        if (completed is not { } done)
        {
            return;
        }

        completed = null;
        if (done.Source.IsCancellationRequested || !ReferenceEquals(running, done.Source)
            || !ReferenceEquals(shown, done.Document))
        {
            return;
        }

        if (done.Symbols is null)
        {
            // The provider is not ready, such as a server that is still starting: ask again soon.
            requestedVersion = -1;
            retryAt = Stopwatch.GetTimestamp() + (long)(RetryAfter.TotalSeconds * Stopwatch.Frequency);
            state = symbols.Count > 0 ? OutlineState.Ready : OutlineState.Unavailable;
            return;
        }

        symbols = done.Symbols;
        state = OutlineState.Ready;
    }
}

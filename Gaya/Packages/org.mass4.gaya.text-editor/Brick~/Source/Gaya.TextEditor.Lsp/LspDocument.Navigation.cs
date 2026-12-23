using System.Collections.Concurrent;

namespace Gaya.TextEditor.Lsp;

public sealed partial class LspDocument
{
    readonly ConcurrentQueue<Action> interfaceWork = new();
    readonly NavigationTargets? navigation;
    CancellationTokenSource? navigating;
    int semanticRefreshRequested;

    internal void RequestSemanticTokensRefresh() => Interlocked.Exchange(ref semanticRefreshRequested, 1);

    /// <summary>Runs on the UI thread what the server's answers queued for it.</summary>
    void RunInterfaceWork()
    {
        if (Interlocked.Exchange(ref semanticRefreshRequested, 0) != 0)
        {
            state.RefreshSemanticTokens();
        }
        while (interfaceWork.TryDequeue(out var work))
        {
            try
            {
                work();
            }
            catch (Exception error)
            {
                logger.LogError(error, "Showing a navigation result of {Uri} failed", Uri);
            }
        }
    }

    void OnNavigationRequested(NavigationRequest request) => _ = NavigateAsync(request);

    /// <summary>Asks the server where a symbol is defined, implemented or used and delivers the answer on the UI thread
    /// by the next <see cref="Update"/>: one place reveals it, several are listed. An answer for text that changed
    /// meanwhile, or for a request a newer one replaced, is dropped.</summary>
    internal async Task NavigateAsync(NavigationRequest request)
    {
        if (navigation is null || Features is not { } features || !features.Supports(request.Kind))
        {
            return;
        }

        var buffer = state.Document.Buffer;
        var version = state.Document.Version;
        var offset = Math.Clamp(request.Offset, 0, buffer.Length);
        var (symbolStart, symbolEnd) = TextNavigation.WordAt(buffer, offset);
        var symbol = buffer.GetText(symbolStart, symbolEnd - symbolStart);
        var source = new CancellationTokenSource();
        Interlocked.Exchange(ref navigating, source)?.Cancel();
        try
        {
            var answer = await RequestAsync(version, NavigationRequests.MethodOf(request.Kind),
                NavigationRequests.ParametersOf(request.Kind, Uri, LspPositions.ToPosition(buffer, offset)),
                source.Token).ConfigureAwait(false);
            if (answer is { } result && version == LatestVersion && !source.IsCancellationRequested)
            {
                Deliver(request.Kind, symbol, version, NavigationRequests.PlacesOf(result));
            }
        }
        catch (OperationCanceledException)
        {
            // A newer request replaced this one.
        }
        catch (Exception error)
        {
            logger.LogError(error, "Navigating from {Uri} failed", Uri);
        }
    }

    void Deliver(NavigationKind kind, string symbol, int version, IReadOnlyList<NavigationPlace> places)
    {
        if (places.Count == 0 && kind != NavigationKind.References)
        {
            logger.LogDebug("The server found nothing for {Kind} in {Uri}", kind, Uri);
        }
        else if (kind == NavigationKind.References || places.Count > 1)
        {
            var title = NavigationRequests.TitleOf(kind);
            var locations = places.Select(static place => place.ToReference()).ToList();
            interfaceWork.Enqueue(() => ShowList(new ReferenceSet(title, symbol, locations)));
        }
        else if (places.Count == 1)
        {
            interfaceWork.Enqueue(() => Reveal(places[0], version));
        }
    }

    void ShowList(ReferenceSet set)
    {
        navigation!.References?.Show(set);
        navigation.ShowReferences?.Invoke();
    }

    void Reveal(NavigationPlace place, int version)
    {
        if (SourcePaths.Same(place.Path, Path))
        {
            if (state.Document.Version == version)
            {
                state.RevealOffset(LspPositions.ToOffset(state.Document.Buffer, place.Position));
            }
        }
        else if (navigation!.Opener is { } opener)
        {
            _ = OpenAsync(opener, place);
        }
        else
        {
            logger.LogWarning("{Path} cannot be opened: the host has no source opener", place.Path);
        }
    }

    async Task OpenAsync(ISourceOpener opener, NavigationPlace place)
    {
        var reference = place.ToReference();
        try
        {
            if (!await opener.OpenAsync(reference.Path, reference.Line, reference.Column).ConfigureAwait(false))
            {
                logger.LogWarning("{Path} could not be opened", place.Path);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "{Path} could not be opened", place.Path);
        }
    }
}

/// <summary>A place the server named: the file and the zero-based position in it.</summary>
/// <param name="Path">The file's local path.</param>
/// <param name="Position">The place, in the protocol's zero-based line and UTF-16 character.</param>
readonly record struct NavigationPlace(string Path, LspPosition Position)
{
    /// <summary>The same place with the 1-based line and column the host's source opener takes.</summary>
    public ReferenceLocation ToReference() => new(Path, Position.Line + 1, Position.Character + 1);
}

/// <summary>The protocol side of the go-to requests: which method, which parameters and what an answer
/// names.</summary>
static class NavigationRequests
{
    public static string MethodOf(NavigationKind kind) => kind switch
    {
        NavigationKind.TypeDefinition => LspMethods.TypeDefinition,
        NavigationKind.Implementation => LspMethods.Implementation,
        NavigationKind.References => LspMethods.References,
        _ => LspMethods.Definition,
    };

    public static string TitleOf(NavigationKind kind) => kind switch
    {
        NavigationKind.TypeDefinition => "Type definitions",
        NavigationKind.Implementation => "Implementations",
        NavigationKind.References => "References",
        _ => "Definitions",
    };

    public static object ParametersOf(NavigationKind kind, string uri, LspPosition position) =>
        kind == NavigationKind.References
            ? new ReferenceParams(new TextDocumentIdentifier(uri), position, new ReferenceContext(true))
            : new TextDocumentPositionParams(new TextDocumentIdentifier(uri), position);

    /// <summary>The places of a location, location list or link list answer, without repeats; links point at their
    /// selection range and anything that is not a local file is skipped.</summary>
    public static List<NavigationPlace> PlacesOf(JsonElement answer)
    {
        var places = new List<NavigationPlace>();
        try
        {
            foreach (var location in LspShapes.Locations(answer))
            {
                if (location is { Uri: not null, Range: not null } && FileUris.ToPath(location.Uri) is { } path
                    && !places.Exists(known => known.Path == path && known.Position == location.Range.Start))
                {
                    places.Add(new NavigationPlace(path, location.Range.Start));
                }
            }
        }
        catch (JsonException)
        {
            places.Clear();
        }
        return places;
    }
}

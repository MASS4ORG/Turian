using System.Diagnostics;

namespace Gaya.TextEditor;

/// <summary>A symbol found in the workspace.</summary>
/// <param name="Name">The symbol's name.</param>
/// <param name="Kind">What it is, such as <c>Class</c>.</param>
/// <param name="Container">The symbol that holds it, or empty.</param>
/// <param name="Path">The absolute path of its file.</param>
/// <param name="Line">The zero-based line of the symbol.</param>
/// <param name="Character">The zero-based character of the symbol.</param>
public sealed record WorkspaceSymbolItem(
    string Name, string Kind, string Container, string Path, int Line, int Character);

/// <summary>Searches the symbols of the whole workspace, such as with the language servers' symbol requests.</summary>
public interface IWorkspaceSymbolSource
{
    /// <summary>Finds the symbols that match a query.</summary>
    /// <param name="query">What the user typed; never empty.</param>
    /// <param name="cancellation">Cancelled when the user typed on.</param>
    /// <returns>The matches, best first; empty when nothing serves the search.</returns>
    Task<IReadOnlyList<WorkspaceSymbolItem>> SearchAsync(string query, CancellationToken cancellation);
}

/// <summary>
/// The state of the Go to Symbol in Workspace box: the query, the matches of the latest query (an older answer is
/// dropped) and opening a match through the host's source opener. Call <see cref="Update"/> on the UI thread each
/// frame.
/// </summary>
/// <param name="source">Where matches come from, or null when no language server can search.</param>
/// <param name="opener">Opens a file at a position, or null when the host has none.</param>
/// <param name="logger">Where a failed search or open is reported.</param>
public sealed class WorkspaceSymbolSearch(IWorkspaceSymbolSource? source, ISourceOpener? opener, ILogger logger)
{
    volatile Answer? answered;
    CancellationTokenSource? running;
    string searched = string.Empty;
    long typedAt;
    string query = string.Empty;
    Task search = Task.CompletedTask;

    sealed record Answer(CancellationTokenSource Source, IReadOnlyList<WorkspaceSymbolItem> Items, string? Error);

    /// <summary>Whether the box is shown.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>The text of the query box.</summary>
    public string Query
    {
        get => query;
        set
        {
            if (!string.Equals(query, value, StringComparison.Ordinal))
            {
                query = value;
                typedAt = Stopwatch.GetTimestamp();
            }
        }
    }

    /// <summary>The matches of the latest query that was answered.</summary>
    public IReadOnlyList<WorkspaceSymbolItem> Results { get; private set; } = [];

    /// <summary>Whether a search is on its way.</summary>
    public bool IsSearching { get; private set; }

    /// <summary>Why the search or the open failed, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Whether a search is possible at all, that is, whether anything serves workspace symbols.</summary>
    public bool IsAvailable => source is not null;

    /// <summary>How long the query must rest before it is searched for.</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Completes once the search in flight has finished; <see cref="Update"/> takes in its answer.</summary>
    public Task Idle => search;

    /// <summary>Shows the box with an empty query.</summary>
    public void Open()
    {
        Reset();
        IsOpen = true;
    }

    /// <summary>Hides the box and drops the search in flight.</summary>
    public void Close()
    {
        IsOpen = false;
        Reset();
    }

    /// <summary>Takes in a finished search and starts one for a query that rested.</summary>
    public void Update()
    {
        if (answered is { } done)
        {
            answered = null;
            if (ReferenceEquals(running, done.Source) && !done.Source.IsCancellationRequested && IsOpen)
            {
                Results = done.Items;
                Error = done.Error;
                IsSearching = false;
            }
        }

        if (!IsOpen || string.Equals(query, searched, StringComparison.Ordinal)
            || Stopwatch.GetElapsedTime(typedAt) < Debounce)
        {
            return;
        }

        searched = query;
        running?.Cancel();
        if (query.Trim().Length == 0 || source is null)
        {
            running = null;
            Results = [];
            IsSearching = false;
            return;
        }

        var cancellation = new CancellationTokenSource();
        running = cancellation;
        IsSearching = true;
        search = RunAsync(source, query.Trim(), cancellation);
    }

    /// <summary>Opens a match and closes the box.</summary>
    /// <param name="item">The match.</param>
    /// <returns>Whether the host opened the file.</returns>
    public async Task<bool> ChooseAsync(WorkspaceSymbolItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (opener is null)
        {
            Error = "This host cannot open files.";
            return false;
        }

        try
        {
            if (await opener.OpenAsync(item.Path, item.Line + 1, item.Character + 1).ConfigureAwait(false))
            {
                IsOpen = false;
                Reset();
                return true;
            }

            Error = "The file could not be opened.";
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "Opening {Path} failed", item.Path);
            Error = error.Message;
        }

        return false;
    }

    void Reset()
    {
        running?.Cancel();
        running = null;
        answered = null;
        search = Task.CompletedTask;
        searched = string.Empty;
        query = string.Empty;
        Results = [];
        IsSearching = false;
        Error = null;
    }

    // A search that was replaced must not overwrite the answer of the one that replaced it.
    void Publish(CancellationTokenSource cancellation, Answer answer)
    {
        if (!cancellation.IsCancellationRequested)
        {
            answered = answer;
        }
    }

    async Task RunAsync(IWorkspaceSymbolSource symbols, string text, CancellationTokenSource cancellation)
    {
        try
        {
            var items = await symbols.SearchAsync(text, cancellation.Token).ConfigureAwait(false);
            Publish(cancellation, new Answer(cancellation, items, null));
        }
        catch (OperationCanceledException)
        {
            // The user typed on; the newer search answers.
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Searching the workspace symbols failed");
            Publish(cancellation, new Answer(cancellation, [], error.Message));
        }
    }
}

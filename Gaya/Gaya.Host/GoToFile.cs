namespace Gaya.Host;

/// <summary>
/// The overlay of Go to File: it lists the workspace's files away from the UI thread each time it opens and opens the
/// one picked, at the line and column typed after its name.
/// </summary>
/// <param name="services">Where the workspace, its listing and the opener are resolved.</param>
/// <param name="logger">Where a failed listing or opening is reported.</param>
sealed class GoToFile(IServiceProvider services, ILogger logger) : IChromeItem, IDisposable
{
    const string Id = "gaya.shell.goToFile";

    readonly PickerBox box = new(Id);
    CancellationTokenSource? cancellation;
    Task<GoToEntry[]>? listing;
    string root = string.Empty;
    GoToEntry[] files = [];
    IReadOnlyList<TreeItem> rows = [];
    string? rowsQuery;
    FileQuery query;

    string T(string source) => services.GetService<IShellLocalization>()?.T(source) ?? source;

    /// <summary>Whether the box is showing.</summary>
    public bool IsOpen => box.IsOpen;

    /// <summary>Hides the box.</summary>
    public void Close() => box.Close();

    /// <summary>Shows the box and starts listing the open workspace's files.</summary>
    public void Open()
    {
        if (services.GetRequiredService<IWorkspaceContext>().RootPath is not { } folder)
        {
            return;
        }

        Cancel();
        root = folder;
        rows = [];
        rowsQuery = null;
        files = [];
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var source = services.GetService<IWorkspaceFiles>();
        listing = Task.Run(() => ListAsync(source, folder, token), token);
        box.Open();
    }

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        if (!box.IsOpen)
        {
            Cancel();
        }
        else if (listing is not null)
        {
            // Frames are drawn on demand, so they are asked for until the listing is taken in.
            gui.RequestFrame();
        }

        box.Render(gui, T(L("Go to File")), T(L("Type a file name")), Rows, OpenRow);
    }

    /// <inheritdoc />
    public void Dispose() => Cancel();

    void Cancel()
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        listing = null;
    }

    static async Task<GoToEntry[]> ListAsync(IWorkspaceFiles? source, string folder, CancellationToken token)
    {
        var paths = await WorkspaceFileList.ListAsync(source, folder, token).ConfigureAwait(false);
        return [.. paths.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            return GoToEntry.Of(folder, path);
        })];
    }

    IReadOnlyList<TreeItem> Rows(string text)
    {
        var changed = TakeListing();
        if (changed || !string.Equals(text, rowsQuery, StringComparison.Ordinal))
        {
            rowsQuery = text;
            query = FileQuery.Parse(text);
            rows = [.. Matches().Select(Row)];
        }

        return rows;
    }

    bool TakeListing()
    {
        if (listing is not { IsCompleted: true } finished)
        {
            return false;
        }

        listing = null;
        if (finished.IsCompletedSuccessfully)
        {
            files = finished.Result;
        }
        else if (finished.Exception is { } failure)
        {
            logger.LogWarning(failure, "Listing the files of {Folder} failed", root);
        }

        return true;
    }

    // shortcut: matched on the UI thread (about 10 ms for 100 000 files), move to the pool for much larger folders.
    IEnumerable<GoToEntry> Matches()
    {
        if (query.Text.Length > 0)
        {
            return FileMatcher.Match(files, query.Text);
        }

        var open = (services.GetService<IOpenFiles>()?.Files ?? []).Select(path => GoToEntry.Of(root, path)).ToList();
        var listed = open.Select(static file => file.Path).ToHashSet(StringComparer.Ordinal);
        return open.Concat(files.Where(file => !listed.Contains(file.Path))).Take(FileMatcher.Limit);
    }

    TreeItem Row(GoToEntry file)
    {
        var icons = services.GetService<IFileIcons>();
        Action<Gui>? icon = null;
        if (icons is not null)
        {
            var id = icons.ForFile(file.Name);
            icon = gui => gui.Icon(gui.ResolveIcon(id) ?? gui.ResolveIcon(FileIconIds.File));
        }

        return new TreeItem($"{Id}/{file.Path}", file.Name, 0, Icon: icon, Tag: file.Path, Detail: file.Folder);
    }

    void OpenRow(TreeItem row) => _ = OpenAsync((string)row.Tag!, query.Line, query.Column);

    async Task OpenAsync(string path, int line, int column)
    {
        try
        {
            if (services.GetService<ISourceOpener>() is { } opener && await opener.OpenAsync(path, line, column))
            {
                return;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Opening {Path} failed", path);
        }

        var name = Path.GetFileName(path);
        services.GetService<INotifications>()?.Show(
            services.GetService<IShellLocalization>()?.T(L("{0} could not be opened."), name)
            ?? $"{name} could not be opened.", StatusKind.Error);
    }
}

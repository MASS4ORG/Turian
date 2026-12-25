namespace Gaya.TextEditor.Dap;

/// <summary>Keeps the breakpoints and the exception filters the user chose in the workspace's settings: it loads them when the
/// page is restored or another workspace opens, and writes them back whenever the user changes them.</summary>
public sealed class DebugPersistence : IDisposable
{
    readonly DebugSettings settings;
    readonly IEditorSettings? editor;
    readonly BreakpointStore breakpoints;
    readonly ExceptionFilterSelection filters;
    readonly ILogger logger;
    readonly int ownerThread = Environment.CurrentManagedThreadId;
    int pendingBreakpoints;
    int pendingFilters;
    string known = string.Empty;
    string? knownFilters;
    volatile bool applying;

    /// <summary>Loads what the settings hold and follows both sides from then on.</summary>
    /// <param name="settings">The page that holds the breakpoints.</param>
    /// <param name="editor">Raises a change when another workspace's settings were loaded and persists ours; null keeps both in memory.</param>
    /// <param name="breakpoints">The user's breakpoints.</param>
    /// <param name="filters">The user's exception filters.</param>
    /// <param name="logger">Where unreadable settings are reported.</param>
    public DebugPersistence(DebugSettings settings, IEditorSettings? editor, BreakpointStore breakpoints,
        ExceptionFilterSelection filters, ILogger logger)
    {
        this.settings = settings;
        this.editor = editor;
        this.breakpoints = breakpoints;
        this.filters = filters;
        this.logger = logger;
        Load();
        breakpoints.Changed += OnBreakpoints;
        filters.Changed += OnFilters;
        if (editor is not null)
        {
            editor.Changed += OnSettings;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        breakpoints.Changed -= OnBreakpoints;
        filters.Changed -= OnFilters;
        if (editor is not null)
        {
            editor.Changed -= OnSettings;
        }

        Update();
    }

    /// <summary>Persists adapter-thread changes on the owning UI thread; call once per frame.</summary>
    public void Update()
    {
        if (Interlocked.Exchange(ref pendingBreakpoints, 0) != 0)
        {
            SaveBreakpoints();
        }

        if (Interlocked.Exchange(ref pendingFilters, 0) != 0)
        {
            SaveFilters();
        }
    }

    string Current() => JsonSerializer.Serialize(
        new BreakpointDocument([.. settings.Breakpoints]), DebugPersistenceContext.Default.BreakpointDocument);

    string? CurrentFilters() => settings.ExceptionFilters is { } selected
        ? JsonSerializer.Serialize(
            new ExceptionFilterDocument([.. selected]), DebugPersistenceContext.Default.ExceptionFilterDocument)
        : null;

    void Load()
    {
        applying = true;
        try
        {
            Interlocked.Exchange(ref pendingBreakpoints, 0);
            Interlocked.Exchange(ref pendingFilters, 0);
            known = Current();
            knownFilters = CurrentFilters();
            breakpoints.Load(known);
            filters.Load(knownFilters);
        }
        catch (JsonException error)
        {
            logger.LogWarning(error, "The saved breakpoints could not be read");
        }
        finally
        {
            applying = false;
        }
    }

    void OnBreakpoints(BreakpointsChange change)
    {
        if (applying || change.Kind != BreakpointChangeKind.Edited)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId != ownerThread)
        {
            Interlocked.Exchange(ref pendingBreakpoints, 1);
            return;
        }

        SaveBreakpoints();
    }

    void SaveBreakpoints()
    {
        var document = JsonSerializer.Deserialize(
            breakpoints.Serialize(), DebugPersistenceContext.Default.BreakpointDocument);
        settings.Breakpoints = document?.Breakpoints ?? [];
        known = Current();
        editor?.NotifyChanged(DebugSettings.PageId);
    }

    void OnFilters()
    {
        if (applying)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId != ownerThread)
        {
            Interlocked.Exchange(ref pendingFilters, 1);
            return;
        }

        SaveFilters();
    }

    void SaveFilters()
    {
        if (filters.Serialize() is not { } json)
        {
            return;
        }

        var chosen = JsonSerializer.Deserialize(
            json, DebugPersistenceContext.Default.ExceptionFilterDocument)?.Selected;
        if (chosen is null || (settings.ExceptionFilters is { } saved && saved.Order().SequenceEqual(chosen.Order())))
        {
            return;
        }

        settings.ExceptionFilters = chosen;
        knownFilters = CurrentFilters();
        editor?.NotifyChanged(DebugSettings.PageId);
    }

    // Another workspace's page was restored over the same object: what it holds replaces what the store has.
    void OnSettings()
    {
        if (!applying && (Current() != known || CurrentFilters() != knownFilters))
        {
            Load();
        }
    }
}

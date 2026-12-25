using System.Collections.Concurrent;

namespace Gaya.TextEditor.Dap;

/// <summary>
/// Runs debugging for the workspace and keeps what the panels and the editor show: the session, the threads and frames, the
/// variables, the watches and the console. Commands may be called from the UI thread; the adapter's answers arrive on other
/// threads and change the state under a lock, bumping <see cref="Version"/> so the UI redraws only what changed. What needs the
/// UI thread, such as opening the stopped file, waits for <see cref="Update"/>.
/// </summary>
public sealed partial class DebugController : IAsyncDisposable
{
    const int MaxConsoleLines = 5000;

    readonly Lock gate = new();
    readonly ConcurrentQueue<string> panelRequests = new();
    readonly IDebugAdapterCatalog catalog;
    readonly IWorkspaceContext workspace;
    readonly LaunchConfigurations configurations;
    readonly DebugSettings settings;
    readonly IEditorSettings? editor;
    readonly ILogger logger;
    readonly List<ConsoleLine> console = [];
    readonly List<WatchEntry> watches = [];
    DebugPhase phase;
    DebugSession? session;
    // The latest session's "Debugging ended." line; a stop waits for it so the console is complete on return.
    Task sessionEnd = Task.CompletedTask;
    CancellationTokenSource? starting;
    LaunchConfiguration? last;
    List<ThreadView> threads = [];
    List<VariableNode> roots = [];
    DapStackFrame? selectedFrame;
    int? selectedThreadId;
    ExecutionLocation? execution;
    ExecutionLocation? reveal;
    string status = string.Empty;
    string? stopSummary;
    int stopGeneration;
    int launchGeneration;
    bool disposed;
    int version;
    int? runToCursor;
    bool shownInspectors;

    /// <summary>A controller over the workspace's breakpoints and launch configurations.</summary>
    /// <param name="catalog">Finds the adapter of a configuration.</param>
    /// <param name="workspace">The open folder.</param>
    /// <param name="configurations">The configurations to start from.</param>
    /// <param name="breakpoints">The breakpoints every session sends.</param>
    /// <param name="filters">The exception filters every session sends.</param>
    /// <param name="settings">Where the watches are kept.</param>
    /// <param name="editor">Persists the settings; null keeps them in memory.</param>
    /// <param name="logger">Receives what the sessions report.</param>
    public DebugController(IDebugAdapterCatalog catalog, IWorkspaceContext workspace,
        LaunchConfigurations configurations, BreakpointStore breakpoints, ExceptionFilterSelection filters, DebugSettings settings, IEditorSettings? editor,
        ILogger logger)
    {
        this.catalog = catalog;
        this.workspace = workspace;
        this.configurations = configurations;
        this.settings = settings;
        this.editor = editor;
        this.logger = logger;
        Breakpoints = breakpoints;
        ExceptionFilters = filters;
        watches.AddRange(settings.Watches.Select(static expression => new WatchEntry(expression)));
        breakpoints.Changed += OnBreakpointChange;
        filters.Changed += Bump;
    }

    /// <summary>Finds the tasks a configuration runs before it starts; without it a configuration cannot name one.</summary>
    public ITaskCatalog? Tasks { get; init; }

    /// <summary>Runs those tasks; without it a configuration cannot name one.</summary>
    public ITaskExecutor? Executor { get; init; }

    /// <summary>Opens the file the program stopped in.</summary>
    public ISourceOpener? Opener { get; init; }

    /// <summary>Brings panels forward.</summary>
    public IShellHost? Shell { get; init; }

    /// <summary>Starts an adapter's process; a test replaces it with a scripted adapter.</summary>
    public Func<DebugAdapterLaunch, Action<string>, IDebugAdapterTransport> StartAdapter { get; init; } =
        static (launch, onError) => DebugAdapterProcess.Start(launch, onError);

    /// <summary>The breakpoints the user set, shared with every session.</summary>
    public BreakpointStore Breakpoints { get; }

    /// <summary>The exception filters the user turned on, shared with every session.</summary>
    public ExceptionFilterSelection ExceptionFilters { get; }

    /// <summary>The protocol types of the debug adapters that are registered, in registration order.</summary>
    public IEnumerable<string> AdapterTypes => catalog.All.Select(static definition => definition.Id);

    /// <summary>The launch configurations to pick from.</summary>
    public LaunchConfigurations Configurations => configurations;

    /// <summary>A number that changes whenever anything a panel shows changed.</summary>
    public int Version => Volatile.Read(ref version);

    /// <summary>Raised, from any thread, whenever <see cref="Version"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Where debugging is.</summary>
    public DebugPhase Phase
    {
        get
        {
            lock (gate)
            {
                return phase;
            }
        }
    }

    /// <summary>Whether a session is starting, running, stopped or ending.</summary>
    public bool IsActive => Phase != DebugPhase.Idle;

    /// <summary>Whether the program is stopped and can be inspected.</summary>
    public bool IsStopped => Phase == DebugPhase.Stopped;

    /// <summary>A line about the session for the toolbar, such as why the program stopped; empty when idle.</summary>
    public string Status
    {
        get
        {
            lock (gate)
            {
                return status;
            }
        }
    }

    /// <summary>The session, while there is one.</summary>
    public DebugSession? Session
    {
        get
        {
            lock (gate)
            {
                return session;
            }
        }
    }

    /// <summary>The configuration the session was started with, for restarting; null before the first start.</summary>
    public LaunchConfiguration? LastConfiguration
    {
        get
        {
            lock (gate)
            {
                return last;
            }
        }
    }

    /// <summary>The threads as of the last stop.</summary>
    public IReadOnlyList<ThreadView> Threads
    {
        get
        {
            lock (gate)
            {
                return [.. threads];
            }
        }
    }

    /// <summary>The thread whose frame is selected, or null.</summary>
    public int? SelectedThreadId
    {
        get
        {
            lock (gate)
            {
                return selectedThreadId;
            }
        }
    }

    /// <summary>The frame whose variables and watches are shown, or null while the program is not stopped.</summary>
    public DapStackFrame? SelectedFrame
    {
        get
        {
            lock (gate)
            {
                return selectedFrame;
            }
        }
    }

    /// <summary>The scopes of the selected frame, each with its variables to expand.</summary>
    public IReadOnlyList<VariableNode> Scopes
    {
        get
        {
            lock (gate)
            {
                return [.. roots];
            }
        }
    }

    /// <summary>The watch expressions with their last values.</summary>
    public IReadOnlyList<WatchEntry> Watches
    {
        get
        {
            lock (gate)
            {
                return [.. watches];
            }
        }
    }

    /// <summary>The debug console's lines, oldest first.</summary>
    public IReadOnlyList<ConsoleLine> Console
    {
        get
        {
            lock (gate)
            {
                return [.. console];
            }
        }
    }

    /// <summary>The line the selected frame is on, or null while the program runs or the frame has no file.</summary>
    public ExecutionLocation? Execution
    {
        get
        {
            lock (gate)
            {
                return execution;
            }
        }
    }

    /// <summary>The adapter's description of the last stop, such as <c>breakpoint</c>, while the program is stopped; else null.</summary>
    public string? StopSummary
    {
        get
        {
            lock (gate)
            {
                return stopSummary;
            }
        }
    }

    /// <summary>Does what needs the UI thread: opens the file the program stopped in and brings panels forward. Call it once per frame.</summary>
    public void Update()
    {
        ExecutionLocation? target;
        lock (gate)
        {
            target = reveal;
            reveal = null;
        }

        while (panelRequests.TryDequeue(out var panel))
        {
            Shell?.ShowPanel(panel);
        }

        if (target is { } place && Opener is { } opener && opener.CanOpenInStudio(place.Path))
        {
            _ = RevealAsync(opener, place);
        }
    }

    /// <summary>Ends the session if there is one and drops what the controller subscribed to.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
        }

        Breakpoints.Changed -= OnBreakpointChange;
        ExceptionFilters.Changed -= Bump;
        configurations.Dispose();
        await StopAsync().ConfigureAwait(false);
    }

    void OnBreakpointChange(BreakpointsChange change) => Bump();

    void Bump()
    {
        Interlocked.Increment(ref version);
        Changed?.Invoke();
    }

    void Log(string category, string text)
    {
        lock (gate)
        {
            AddConsoleLocked(category, text);
        }

        Bump();
    }

    void AddConsoleLocked(string category, string text)
    {
        foreach (var line in text.Split('\n'))
        {
            console.Add(new ConsoleLine(category, line.TrimEnd('\r')));
        }

        if (console.Count > MaxConsoleLines)
        {
            console.RemoveRange(0, console.Count - MaxConsoleLines);
        }
    }

    async Task RevealAsync(ISourceOpener opener, ExecutionLocation place)
    {
        try
        {
            await opener.OpenAsync(place.Path, place.Line, Math.Max(place.Column, 1)).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Could not show {Path}", place.Path);
        }
    }
}

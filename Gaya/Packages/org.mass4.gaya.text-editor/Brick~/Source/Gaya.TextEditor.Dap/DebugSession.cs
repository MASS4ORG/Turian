namespace Gaya.TextEditor.Dap;

/// <summary>One debugging session against one debug adapter: it performs the Debug Adapter Protocol start-up in the order the
/// protocol demands, keeps the session's state, sends the breakpoints and runs the debuggee on request. Nothing here knows of a
/// window; the host reads the state and subscribes to the events. Events come from the adapter's reader thread or from the
/// thread that called, so a subscriber must neither block nor wait for the session's own replies.</summary>
public sealed partial class DebugSession : IAsyncDisposable
{
    readonly IDebugAdapterTransport transport;
    readonly DapConnection connection;
    readonly DebugSessionOptions options;
    readonly Action<string>? log;
    readonly Lock gate = new();
    readonly CancellationTokenSource lifetime = new();
    readonly TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    DebugSessionState state = DebugSessionState.Initializing;
    volatile DapCapabilities capabilities = new();
    List<DapThread> threads = [];
    int? stoppedThreadId;
    string? stopReason;
    string? stopDescription;
    int? exitCode;
    string? terminationReason;
    volatile bool stopping;
    int started;
    int disposed;

    /// <summary>A session that speaks to the adapter behind <paramref name="transport"/>, which it owns and ends with itself.</summary>
    /// <param name="transport">The adapter's streams.</param>
    /// <param name="options">What to tell the adapter and how to start the debuggee.</param>
    /// <param name="breakpoints">The breakpoints to send; a store of the session's own when null.</param>
    /// <param name="exceptionFilters">The exception filters to send; a selection of the session's own when null.</param>
    /// <param name="log">Receives what went wrong without stopping the session.</param>
    public DebugSession(
        IDebugAdapterTransport transport,
        DebugSessionOptions options,
        BreakpointStore? breakpoints = null,
        ExceptionFilterSelection? exceptionFilters = null,
        Action<string>? log = null)
    {
        this.transport = transport;
        this.options = options;
        this.log = log;
        Breakpoints = breakpoints ?? new BreakpointStore();
        ExceptionFilters = exceptionFilters ?? new ExceptionFilterSelection();
        connection = new DapConnection(transport.Input, transport.Output, log: log);
        connection.OnEvent(DapEventNames.Initialized, _ => OnInitialized());
        connection.OnEvent<DapStoppedEvent>(DapEventNames.Stopped, OnStopped);
        connection.OnEvent<DapContinuedEvent>(DapEventNames.Continued, OnContinued);
        connection.OnEvent<DapExitedEvent>(DapEventNames.Exited, OnExited);
        connection.OnEvent(DapEventNames.Terminated, _ => Terminate(null));
        connection.OnEvent<DapOutputEvent>(DapEventNames.Output, OnOutput);
        connection.OnEvent<DapThreadEvent>(DapEventNames.Thread, OnThread);
        connection.OnEvent<DapBreakpointEvent>(DapEventNames.Breakpoint, e => Breakpoints.ApplyAdapterEvent(e));
        connection.OnRequest<DapRunInTerminalArguments>(DapCommands.RunInTerminal, RunInTerminalAsync);
        connection.Closed += reason => Terminate(stopping ? null : reason?.Message ?? "The debug adapter closed its connection");
        _ = transport.Exited.ContinueWith(
            _ => Terminate(stopping ? null : "The debug adapter exited"), TaskScheduler.Default);
        Breakpoints.Changed += OnBreakpointsChanged;
        ExceptionFilters.Changed += OnExceptionFiltersChanged;
    }

    /// <summary>The breakpoints this session sends and whose verification it records.</summary>
    public BreakpointStore Breakpoints { get; }

    /// <summary>The exception filters this session sends.</summary>
    public ExceptionFilterSelection ExceptionFilters { get; }

    /// <summary>Where the session is in its life.</summary>
    public DebugSessionState State
    {
        get
        {
            lock (gate)
            {
                return state;
            }
        }
    }

    /// <summary>What the adapter can do; nothing until <see cref="StartAsync"/> has had the adapter's answer.</summary>
    public DapCapabilities Capabilities => capabilities;

    /// <summary>The threads as far as the session knows: the last <see cref="GetThreadsAsync"/> answer, adjusted by thread events.</summary>
    public IReadOnlyList<DapThread> Threads
    {
        get
        {
            lock (gate)
            {
                return [.. threads];
            }
        }
    }

    /// <summary>The thread the debuggee stopped on, while it is stopped; else null.</summary>
    public int? StoppedThreadId
    {
        get
        {
            lock (gate)
            {
                return state == DebugSessionState.Stopped ? stoppedThreadId : null;
            }
        }
    }

    /// <summary>Why the debuggee stopped, such as <c>breakpoint</c> or <c>step</c>, while it is stopped; else null.</summary>
    public string? StopReason
    {
        get
        {
            lock (gate)
            {
                return state == DebugSessionState.Stopped ? stopReason : null;
            }
        }
    }

    /// <summary>The adapter's description of the stop, while it is stopped; else null.</summary>
    public string? StopDescription
    {
        get
        {
            lock (gate)
            {
                return state == DebugSessionState.Stopped ? stopDescription : null;
            }
        }
    }

    /// <summary>The debuggee's exit code once it has ended; else null.</summary>
    public int? ExitCode
    {
        get
        {
            lock (gate)
            {
                return exitCode;
            }
        }
    }

    /// <summary>Why the session ended when it was not by the debuggee ending or the client stopping it, such as an adapter that
    /// crashed or a start-up that failed; else null.</summary>
    public string? TerminationReason
    {
        get
        {
            lock (gate)
            {
                return terminationReason;
            }
        }
    }

    /// <summary>Completes, never faulted, when the session reaches <see cref="DebugSessionState.Terminated"/>.</summary>
    public Task Ended => ended.Task;

    /// <summary>Raised with the new state each time it changes.</summary>
    public event Action<DebugSessionState>? StateChanged;

    /// <summary>Raised when the debuggee stops, with the adapter's description of why.</summary>
    public event Action<DapStoppedEvent>? Stopped;

    /// <summary>Raised when the adapter says the debuggee resumed on its own account.</summary>
    public event Action<DapContinuedEvent>? Continued;

    /// <summary>Raised for each piece of text the debuggee or adapter writes.</summary>
    public event Action<DebugOutput>? Output;

    /// <summary>Raised with the exit code when the debuggee ends.</summary>
    public event Action<int>? Exited;

    /// <summary>Raised once when the session ends, with the reason when it was not the normal end.</summary>
    public event Action<string?>? Terminated;

    /// <summary>Raised with the files whose breakpoints the adapter verified, moved or dropped.</summary>
    public event Action<IReadOnlyList<string>>? BreakpointsChanged;

    /// <summary>Ends the session if it still runs, asks the adapter to stop, and kills the adapter's process.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }
        stopping = true;
        Breakpoints.Changed -= OnBreakpointsChanged;
        ExceptionFilters.Changed -= OnExceptionFiltersChanged;
        await lifetime.CancelAsync().ConfigureAwait(false);
        await transport.DisposeAsync().ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
        Terminate(null);
    }

    void Raise<T>(Action<T>? handler, T value)
    {
        try
        {
            handler?.Invoke(value);
        }
        catch (Exception error)
        {
            log?.Invoke($"A debug session subscriber failed: {error}");
        }
    }

    bool Transition(DebugSessionState next, Func<DebugSessionState, bool> from)
    {
        lock (gate)
        {
            if (!from(state) || state == next)
            {
                return false;
            }
            state = next;
        }
        Raise(StateChanged, next);
        return true;
    }

    void Terminate(string? reason)
    {
        lock (gate)
        {
            if (state == DebugSessionState.Terminated)
            {
                return;
            }
            state = DebugSessionState.Terminated;
            terminationReason = reason;
        }
        Breakpoints.ResetVerification();
        Raise(StateChanged, DebugSessionState.Terminated);
        Raise(Terminated, reason);
        ended.TrySetResult();
    }
}

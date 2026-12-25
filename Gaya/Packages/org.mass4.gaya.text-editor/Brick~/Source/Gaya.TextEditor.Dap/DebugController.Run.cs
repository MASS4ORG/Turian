namespace Gaya.TextEditor.Dap;

public sealed partial class DebugController
{
    /// <summary>Resumes the stopped program.</summary>
    public Task ContinueAsync() => ControlAsync(static (session, _) => session.ContinueAsync(), resumes: true);

    /// <summary>Asks the running program to stop.</summary>
    public Task PauseAsync() => ControlAsync(static (session, _) => session.PauseAsync(), requireStopped: false);

    /// <summary>Runs to the next line of the same method.</summary>
    public Task StepOverAsync() => ControlAsync(static (session, _) => session.NextAsync(), resumes: true);

    /// <summary>Runs into the call on the current line.</summary>
    public Task StepIntoAsync() => ControlAsync(static (session, _) => session.StepInAsync(), resumes: true);

    /// <summary>Runs until the current method returns.</summary>
    public Task StepOutAsync() => ControlAsync(static (session, _) => session.StepOutAsync(), resumes: true);

    /// <summary>Whether the control commands can run: continue and the steps need a stopped program, pause a running one.</summary>
    public bool CanPause => Phase == DebugPhase.Running;

    /// <summary>Resumes the program and stops it again at a line, which is how running to the cursor works.</summary>
    /// <param name="path">The file.</param>
    /// <param name="line">The one-based line.</param>
    public async Task RunToLineAsync(string path, int line)
    {
        if (!IsStopped)
        {
            return;
        }

        RemoveRunToCursor();
        runToCursor = Breakpoints.Add(path, line).Id;
        await ContinueAsync().ConfigureAwait(false);
    }

    /// <summary>Puts a breakpoint on a line or takes the one there away; true when it put one.</summary>
    public bool ToggleBreakpoint(string path, int line) => Breakpoints.Toggle(path, line);

    // A command that resumes the program marks it running at once, so a second press does not send a second step;
    // the stop's data stays until the adapter accepted the command, and comes back as it was when it refused.
    async Task ControlAsync(Func<DebugSession, int?, Task> action, bool requireStopped = true, bool resumes = false)
    {
        DebugSession? current;
        int generation;
        lock (gate)
        {
            current = session;
            generation = stopGeneration;
            if (current is null || (requireStopped ? phase != DebugPhase.Stopped : phase != DebugPhase.Running))
            {
                return;
            }

            if (resumes)
            {
                phase = DebugPhase.Running;
                status = $"Debugging {last?.Name}";
            }
        }

        if (resumes)
        {
            Bump();
        }

        try
        {
            await action(current, SelectedThreadId).ConfigureAwait(false);
            Resumed(generation, resumes);
        }
        catch (Exception error) when (error is DapException or InvalidOperationException)
        {
            Refused(generation, resumes);
            Log("important", error is DapException rejected ? Reason(rejected) : error.Message);
        }
    }

    void Resumed(int generation, bool resumes)
    {
        if (!resumes)
        {
            return;
        }

        lock (gate)
        {
            if (stopGeneration == generation && phase == DebugPhase.Running)
            {
                ClearStopLocked();
            }
        }

        Bump();
    }

    void Refused(int generation, bool resumes)
    {
        if (!resumes)
        {
            return;
        }

        lock (gate)
        {
            if (stopGeneration == generation && phase == DebugPhase.Running)
            {
                phase = DebugPhase.Stopped;
                status = $"Paused: {stopSummary}";
            }
        }

        Bump();
    }

    void RemoveRunToCursor()
    {
        if (runToCursor is { } id)
        {
            runToCursor = null;
            Breakpoints.Remove(id);
        }
    }

    void OnStopped(DebugSession source, DapStoppedEvent stop)
    {
        int generation;
        lock (gate)
        {
            if (!ReferenceEquals(source, session) || phase is DebugPhase.Idle or DebugPhase.Stopping)
            {
                return;
            }

            phase = DebugPhase.Stopped;
            ClearStopLocked();
            generation = stopGeneration;
            stopSummary = Describe(stop);
            status = $"Paused: {stopSummary}";
        }

        RemoveRunToCursor();
        Bump();
        if (stop.Reason == "exception")
        {
            Log("important", $"Paused on exception: {stop.Text ?? stop.Description}");
        }

        _ = RefreshStopAsync(source, stop, generation);
    }

    void OnResumed(DebugSession source)
    {
        lock (gate)
        {
            if (!ReferenceEquals(source, session) || source.State != DebugSessionState.Running
                || phase is not (DebugPhase.Stopped or DebugPhase.Running))
            {
                return;
            }

            phase = DebugPhase.Running;
            status = $"Debugging {last?.Name}";
            ClearStopLocked();
        }

        Bump();
    }

    // Drops everything that is good only while the program is stopped.
    void ClearStopLocked()
    {
        stopGeneration++;
        threads = [];
        roots = [];
        selectedFrame = null;
        selectedThreadId = null;
        execution = null;
        stopSummary = null;
    }

    static string Describe(DapStoppedEvent stop) => stop.Reason switch
    {
        "breakpoint" => "breakpoint",
        "step" => "step",
        "pause" => "paused",
        "entry" => "entry",
        "exception" => stop.Text is { Length: > 0 } text ? $"exception, {text}" : "exception",
        var other => stop.Description ?? other,
    };
}

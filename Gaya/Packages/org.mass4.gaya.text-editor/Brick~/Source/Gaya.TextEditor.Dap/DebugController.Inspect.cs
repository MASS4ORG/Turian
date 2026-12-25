namespace Gaya.TextEditor.Dap;

public sealed partial class DebugController
{
    /// <summary>Makes a frame the one whose variables and watches are shown and whose line the editor marks.</summary>
    /// <param name="threadId">The thread of the frame.</param>
    /// <param name="frame">The frame.</param>
    public void SelectFrame(int threadId, DapStackFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        int generation;
        DebugSession? current;
        lock (gate)
        {
            if (phase != DebugPhase.Stopped || session is null)
            {
                return;
            }

            current = session;
            generation = stopGeneration;
            selectedThreadId = threadId;
            selectedFrame = frame;
            roots = [];
            ShowFrameLocked(frame);
        }

        Bump();
        _ = InspectFrameAsync(current, frame, generation);
    }

    /// <summary>Asks for a thread's frames when they are not known, which the Call Stack does when the thread is expanded.</summary>
    public void LoadFrames(int threadId)
    {
        DebugSession? current;
        int generation;
        lock (gate)
        {
            var known = threads.Find(thread => thread.Id == threadId);
            if (known is not { Frames: null } || phase != DebugPhase.Stopped)
            {
                return;
            }

            current = session;
            generation = stopGeneration;
            threads[threads.IndexOf(known)] = known with { Frames = [] };
        }

        _ = LoadFramesAsync(current!, threadId, generation);
    }

    /// <summary>Reads the children of a variable when they are not known; they arrive in <see cref="VariableNode.Children"/>.</summary>
    public void LoadChildren(VariableNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        DebugSession? current;
        int generation;
        lock (gate)
        {
            if (node.Children is not null || node.IsLoading || !node.HasChildren || phase != DebugPhase.Stopped)
            {
                return;
            }

            node.IsLoading = true;
            current = session;
            generation = stopGeneration;
        }

        _ = LoadChildrenAsync(current!, node, generation);
    }

    /// <summary>Evaluates an expression the user typed in the debug console and writes the result there.</summary>
    /// <param name="expression">The expression.</param>
    public async Task EvaluateInConsoleAsync(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return;
        }

        Log("input", expression);
        DebugSession? current;
        int? frame;
        lock (gate)
        {
            current = session;
            frame = phase == DebugPhase.Stopped ? selectedFrame?.Id : null;
        }

        if (current is null)
        {
            Log("error", "Start debugging to evaluate expressions.");
            return;
        }

        try
        {
            var result = await current.EvaluateAsync(expression, frame, EvaluateContext.Repl).ConfigureAwait(false);
            Log("result", result.Result);
            await RefreshInspectionAsync().ConfigureAwait(false);
        }
        catch (DapException error)
        {
            Log("error", Reason(error));
        }
    }

    /// <summary>Evaluates an expression under the mouse in the selected frame.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="cancellation">Cancels the wait when the pointer moves on.</param>
    /// <returns>The value as text and its type, or null when the program is not stopped or the adapter cannot tell.</returns>
    public async Task<(string Value, string? Type)?> EvaluateForHoverAsync(
        string expression, CancellationToken cancellation)
    {
        DebugSession? current;
        int? frame;
        lock (gate)
        {
            current = session;
            frame = phase == DebugPhase.Stopped ? selectedFrame?.Id : null;
        }

        if (current is null || frame is null)
        {
            return null;
        }

        try
        {
            var result = await current.EvaluateAsync(expression, frame, EvaluateContext.Hover, cancellation)
                .ConfigureAwait(false);
            return (result.Result, result.Type);
        }
        catch (DapException)
        {
            return null;
        }
    }

    /// <summary>Adds a watch expression.</summary>
    public void AddWatch(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return;
        }

        lock (gate)
        {
            watches.Add(new WatchEntry(expression.Trim()));
        }

        SaveWatches();
        _ = RefreshWatchesAsync();
    }

    /// <summary>Changes the expression of a watch.</summary>
    public void EditWatch(WatchEntry watch, string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            RemoveWatch(watch);
            return;
        }

        lock (gate)
        {
            watch.Expression = expression.Trim();
            watch.Value = null;
            watch.Error = null;
            watch.Node = null;
        }

        SaveWatches();
        _ = RefreshWatchesAsync();
    }

    /// <summary>Removes a watch.</summary>
    public void RemoveWatch(WatchEntry watch)
    {
        lock (gate)
        {
            watches.Remove(watch);
        }

        SaveWatches();
        Bump();
    }

    /// <summary>Evaluates every watch in the selected frame again, such as after the user changed a variable.</summary>
    public Task RefreshWatchesAsync() => EvaluateWatchesAsync();

    async Task RefreshStopAsync(DebugSession source, DapStoppedEvent stop, int generation)
    {
        try
        {
            var all = await source.GetThreadsAsync().ConfigureAwait(false);
            var current = stop.ThreadId ?? source.StoppedThreadId ?? all.FirstOrDefault()?.Id;
            if (current is null)
            {
                return;
            }

            var frames = (await source.GetStackTraceAsync(current.Value).ConfigureAwait(false)).StackFrames ?? [];
            var top = frames.FirstOrDefault(HasFile) ?? frames.FirstOrDefault();
            lock (gate)
            {
                if (generation != stopGeneration)
                {
                    return;
                }

                threads =
                [
                    .. all.Select(thread => new ThreadView(
                        thread.Id, thread.Name, thread.Id == current ? frames : null, thread.Id == current)),
                ];
                selectedThreadId = current;
                selectedFrame = top;
                if (top is not null)
                {
                    ShowFrameLocked(top);
                }
            }

            Bump();
            ShowInspectors();
            if (top is not null)
            {
                await InspectFrameAsync(source, top, generation).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is DapException or OperationCanceledException or ObjectDisposedException)
        {
            logger.LogDebug(error, "Could not read where the program stopped");
        }
    }

    async Task InspectFrameAsync(DebugSession source, DapStackFrame frame, int generation)
    {
        try
        {
            var scopes = await source.GetScopesAsync(frame.Id).ConfigureAwait(false);
            lock (gate)
            {
                if (generation != stopGeneration)
                {
                    return;
                }

                roots =
                [
                    .. scopes.Select(static (scope, index) => new VariableNode(
                        $"scope{index}", scope.Name, string.Empty, null, scope.VariablesReference)
                    {
                        IsExpensive = scope.Expensive,
                    }),
                ];
            }

            Bump();
            await EvaluateWatchesAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is DapException or OperationCanceledException or ObjectDisposedException)
        {
            logger.LogDebug(error, "Could not read the variables of a frame");
        }
    }

    async Task LoadFramesAsync(DebugSession source, int threadId, int generation)
    {
        IReadOnlyList<DapStackFrame> frames = [];
        try
        {
            frames = (await source.GetStackTraceAsync(threadId).ConfigureAwait(false)).StackFrames ?? [];
        }
        catch (Exception error) when (error is DapException or OperationCanceledException or ObjectDisposedException)
        {
            logger.LogDebug(error, "Could not read the stack of thread {Thread}", threadId);
        }

        lock (gate)
        {
            if (generation != stopGeneration)
            {
                return;
            }

            var index = threads.FindIndex(thread => thread.Id == threadId);
            if (index >= 0)
            {
                threads[index] = threads[index] with { Frames = frames };
            }
        }

        Bump();
    }

    async Task LoadChildrenAsync(DebugSession source, VariableNode node, int generation)
    {
        List<VariableNode> children = [];
        string? error = null;
        try
        {
            var variables = await source.GetVariablesAsync(node.VariablesReference).ConfigureAwait(false);
            children =
            [
                .. variables.Select((variable, index) => new VariableNode(
                    $"{node.Id}/{index}", variable.Name, variable.Value, variable.Type, variable.VariablesReference,
                    variable.EvaluateName)),
            ];
        }
        catch (Exception failure)
            when (failure is DapException or OperationCanceledException or ObjectDisposedException)
        {
            error = failure is DapException rejected ? Reason(rejected) : failure.Message;
        }

        lock (gate)
        {
            if (generation != stopGeneration)
            {
                return;
            }

            node.Error = error;
            node.Children = children;
            node.IsLoading = false;
        }

        Bump();
    }

    async Task RefreshInspectionAsync()
    {
        DebugSession? current;
        DapStackFrame? frame;
        int generation;
        lock (gate)
        {
            current = session;
            frame = phase == DebugPhase.Stopped ? selectedFrame : null;
            generation = stopGeneration;
        }

        if (current is not null && frame is not null)
        {
            await InspectFrameAsync(current, frame, generation).ConfigureAwait(false);
        }
    }

    async Task EvaluateWatchesAsync()
    {
        DebugSession? current;
        int? frame;
        WatchEntry[] entries;
        int generation;
        lock (gate)
        {
            current = session;
            frame = phase == DebugPhase.Stopped ? selectedFrame?.Id : null;
            entries = [.. watches];
            generation = stopGeneration;
        }

        if (current is null || frame is null || entries.Length == 0)
        {
            Bump();
            return;
        }

        for (var index = 0; index < entries.Length; index++)
        {
            var (value, error, node) = await EvaluateWatchAsync(current, entries[index], frame.Value, index)
                .ConfigureAwait(false);
            lock (gate)
            {
                if (generation != stopGeneration)
                {
                    return;
                }

                entries[index].Value = value;
                entries[index].Error = error;
                entries[index].Node = node;
            }
        }

        Bump();
    }

    static async Task<(string? Value, string? Error, VariableNode? Node)> EvaluateWatchAsync(
        DebugSession source, WatchEntry watch, int frame, int index)
    {
        try
        {
            var result = await source.EvaluateAsync(watch.Expression, frame, EvaluateContext.Watch)
                .ConfigureAwait(false);
            var node = result.VariablesReference > 0
                ? new VariableNode(
                    $"watch{index}", watch.Expression, result.Result, result.Type, result.VariablesReference)
                : null;
            return (result.Result, null, node);
        }
        catch (DapException error)
        {
            return (null, Reason(error), null);
        }
    }

    void SaveWatches()
    {
        lock (gate)
        {
            settings.Watches = [.. watches.Select(static watch => watch.Expression)];
        }

        editor?.NotifyChanged(DebugSettings.PageId);
        Bump();
    }

    void ShowInspectors()
    {
        if (shownInspectors)
        {
            return;
        }

        shownInspectors = true;
        panelRequests.Enqueue(DebugPanelIds.Variables);
        panelRequests.Enqueue(DebugPanelIds.CallStack);
    }

    // The editor marks the frame's line and the host opens its file, but only for a frame that has a file.
    void ShowFrameLocked(DapStackFrame frame)
    {
        if (frame.Source?.Path is { Length: > 0 } path && Path.IsPathFullyQualified(path))
        {
            execution = new ExecutionLocation(path, frame.Line, frame.Column);
            reveal = execution;
        }
        else
        {
            execution = null;
        }
    }

    /// <summary>What the adapter said about a refused request, without the command in front of it.</summary>
    internal static string Reason(DapException error) =>
        error.Message.StartsWith(error.Command + ": ", StringComparison.Ordinal)
            ? error.Message[(error.Command.Length + 2)..]
            : error.Message;

    static bool HasFile(DapStackFrame frame) =>
        frame.Source?.Path is { Length: > 0 } path && Path.IsPathFullyQualified(path) && File.Exists(path);
}

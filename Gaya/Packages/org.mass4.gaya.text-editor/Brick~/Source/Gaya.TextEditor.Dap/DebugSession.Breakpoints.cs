namespace Gaya.TextEditor.Dap;

public sealed partial class DebugSession
{
    readonly SemaphoreSlim sendGate = new(1, 1);
    readonly List<string> dirtyPaths = [];
    readonly HashSet<string> sentPaths = new(BreakpointStore.PathComparer);
    bool filtersDirty;

    void OnBreakpointsChanged(BreakpointsChange change)
    {
        if (change.Kind == BreakpointChangeKind.Verification)
        {
            Raise(BreakpointsChanged, change.Paths);
            return;
        }
        bool live;
        lock (gate)
        {
            foreach (var path in change.Paths)
            {
                MarkDirtyLocked(path);
            }
            live = state is DebugSessionState.Running or DebugSessionState.Stopped;
        }
        if (live)
        {
            _ = FlushQuietlyAsync();
        }
    }

    void OnExceptionFiltersChanged()
    {
        bool live;
        lock (gate)
        {
            filtersDirty = true;
            live = state is DebugSessionState.Running or DebugSessionState.Stopped;
        }
        if (live)
        {
            _ = FlushQuietlyAsync();
        }
    }

    void MarkDirtyLocked(string path)
    {
        if (!dirtyPaths.Contains(path, BreakpointStore.PathComparer))
        {
            dirtyPaths.Add(path);
        }
    }

    async Task FlushQuietlyAsync()
    {
        try
        {
            await FlushAsync(lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is DapException or OperationCanceledException or ObjectDisposedException)
        {
            log?.Invoke($"The breakpoints could not be sent: {error.Message}");
        }
    }

    /// <summary>Sends what changed since the last send, a file at a time and the exception filters last, one send at a time
    /// so that an answer never overwrites a newer one.</summary>
    async Task FlushAsync(CancellationToken cancellation)
    {
        await sendGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            while (true)
            {
                string? path = null;
                var filters = false;
                lock (gate)
                {
                    if (dirtyPaths.Count > 0)
                    {
                        path = dirtyPaths[0];
                        dirtyPaths.RemoveAt(0);
                    }
                    else
                    {
                        filters = filtersDirty;
                        filtersDirty = false;
                    }
                }
                if (path is not null)
                {
                    await SendBreakpointsAsync(path, cancellation).ConfigureAwait(false);
                }
                else if (filters)
                {
                    await SendExceptionFiltersAsync(cancellation).ConfigureAwait(false);
                }
                else
                {
                    return;
                }
            }
        }
        finally
        {
            sendGate.Release();
        }
    }

    async Task SendBreakpointsAsync(string path, CancellationToken cancellation)
    {
        var sent = Breakpoints.Get(path).Where(b => b.Enabled && IsSendable(b)).ToList();
        if (sent.Count == 0 && !sentPaths.Contains(path))
        {
            return;
        }
        var arguments = new DapSetBreakpointsArguments(
            new DapSource(Path.GetFileName(path), path), [.. sent.Select(ToProtocol)]);
        try
        {
            var response = await connection.RequestAsync<DapSetBreakpointsResponse>(
                DapCommands.SetBreakpoints, arguments, cancellation).ConfigureAwait(false);
            if (sent.Count == 0)
            {
                sentPaths.Remove(path);
            }
            else
            {
                sentPaths.Add(path);
            }
            Breakpoints.ApplyAdapterResults(path, sent, response.Breakpoints ?? []);
        }
        catch (DapException error)
        {
            log?.Invoke($"The adapter did not accept the breakpoints of {path}: {error.Message}");
        }
    }

    async Task SendExceptionFiltersAsync(CancellationToken cancellation)
    {
        if (capabilities.ExceptionBreakpointFilters is not { Count: > 0 })
        {
            return;
        }
        try
        {
            await connection.RequestAsync(
                DapCommands.SetExceptionBreakpoints,
                new DapSetExceptionBreakpointsArguments([.. ExceptionFilters.Selected]),
                cancellation).ConfigureAwait(false);
        }
        catch (DapException error)
        {
            log?.Invoke($"The adapter did not accept the exception filters: {error.Message}");
        }
    }

    bool IsSendable(SourceBreakpoint breakpoint) =>
        string.IsNullOrEmpty(breakpoint.LogMessage) || capabilities.SupportsLogPoints == true;

    DapSourceBreakpoint ToProtocol(SourceBreakpoint breakpoint) =>
        new(
            breakpoint.Line,
            breakpoint.Column,
            capabilities.SupportsConditionalBreakpoints == true ? NullIfEmpty(breakpoint.Condition) : null,
            capabilities.SupportsHitConditionalBreakpoints == true ? NullIfEmpty(breakpoint.HitCondition) : null,
            NullIfEmpty(breakpoint.LogMessage));

    static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

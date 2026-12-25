namespace Gaya.TextEditor.Dap;

public sealed partial class DebugSession
{
    /// <summary>Starts the adapter's conversation and performs the start-up in the protocol's order: <c>initialize</c>, then
    /// <c>launch</c> or <c>attach</c> (whose answer may come late), then, once the adapter says it is <c>initialized</c>, every
    /// breakpoint and exception filter and <c>configurationDone</c>. Returns when the adapter has answered the launch; by then
    /// the session is running, stopped (on entry, say) or, for a debuggee that already ended, terminated.</summary>
    /// <exception cref="DapException">The adapter refused a request that cannot be skipped, or it ended; the session is then terminated.</exception>
    /// <exception cref="OperationCanceledException">The start was cancelled; the session is then terminated.</exception>
    public async Task StartAsync(CancellationToken cancellation = default)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
        {
            throw new InvalidOperationException("The debug session was started already");
        }
        connection.Start();
        try
        {
            var arguments = new DapInitializeArguments(
                options.AdapterId,
                ClientId: "gaya",
                ClientName: options.ClientName,
                SupportsRunInTerminalRequest: options.RunInTerminal is not null);
            capabilities = await connection.RequestAsync<DapCapabilities>(DapCommands.Initialize, arguments, cancellation)
                .ConfigureAwait(false);
            ExceptionFilters.Offer(capabilities.ExceptionBreakpointFilters);
            var command = options.Start == DebugStartKind.Attach ? DapCommands.Attach : DapCommands.Launch;
            var launch = connection.RequestAsync(command, options.Configuration, cancellation);
            _ = launch.ContinueWith(static failed => _ = failed.Exception, TaskContinuationOptions.OnlyOnFaulted);
            await WaitForInitializedAsync(launch, cancellation).ConfigureAwait(false);
            await ConfigureAsync(cancellation).ConfigureAwait(false);
            await launch.ConfigureAwait(false);
            Transition(DebugSessionState.Running, static from => from == DebugSessionState.Configuring);
            await FlushAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Terminate(error is OperationCanceledException ? "The start was cancelled" : error.Message);
            throw;
        }
    }

    async Task WaitForInitializedAsync(Task launch, CancellationToken cancellation)
    {
        var watched = launch;
        while (!initialized.Task.IsCompleted)
        {
            var first = await Task.WhenAny(initialized.Task, watched, ended.Task).WaitAsync(cancellation).ConfigureAwait(false);
            if (first == ended.Task)
            {
                throw new InvalidOperationException(
                    TerminationReason ?? "The debug session ended before the adapter was ready for breakpoints");
            }
            if (first == watched)
            {
                await watched.ConfigureAwait(false);
                watched = new TaskCompletionSource().Task;
            }
        }
    }

    async Task ConfigureAsync(CancellationToken cancellation)
    {
        lock (gate)
        {
            foreach (var path in Breakpoints.Paths)
            {
                MarkDirtyLocked(path);
            }
            filtersDirty = true;
        }
        await FlushAsync(cancellation).ConfigureAwait(false);
        if (capabilities.SupportsConfigurationDoneRequest == true)
        {
            await connection.RequestAsync(DapCommands.ConfigurationDone, null, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Ends the session politely and then for certain: asks the adapter to <c>terminate</c> the debuggee when it can,
    /// else to <c>disconnect</c> and end the debuggee, waits up to <see cref="DebugSessionOptions.StopTimeout"/> for each,
    /// and kills the adapter's process whatever came of it. Does nothing more once the session has ended.</summary>
    public async Task StopAsync(CancellationToken cancellation = default)
    {
        stopping = true;
        try
        {
            if (State != DebugSessionState.Terminated)
            {
                var done = capabilities.SupportsTerminateRequest == true
                    && await AskToEndAsync(DapCommands.Terminate, new DapTerminateArguments(), true, cancellation)
                        .ConfigureAwait(false);
                if (!done)
                {
                    await AskToEndAsync(
                        DapCommands.Disconnect, new DapDisconnectArguments(TerminateDebuggee: true), false, cancellation)
                        .ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Terminate(null);
            await transport.DisposeAsync().ConfigureAwait(false);
        }
    }

    async Task<bool> AskToEndAsync(string command, object arguments, bool waitForEnd, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(options.StopTimeout);
        try
        {
            await connection.RequestAsync(command, arguments, limit.Token).ConfigureAwait(false);
            if (waitForEnd)
            {
                await ended.Task.WaitAsync(limit.Token).ConfigureAwait(false);
            }
            return true;
        }
        catch (DapException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return false;
        }
    }
}

namespace Turian.Editor.Core.Play;

/// <summary>Starts and supervises one redirected child process, including bounded shutdown.</summary>
public sealed class PlayProcessSupervisor : IAsyncDisposable
{
    // Longer lines are split so one runaway line cannot grow the buffer without bound.
    const int MaximumLineLength = 4096;

    readonly Process process;
    readonly PlayProcessSupervisorOptions options;
    readonly Task stdout;
    readonly Task stderr;
    readonly Task<PlayProcessExit> completion;
    readonly Action<PlayProcessExit>? terminal;
    volatile bool running = true;
    int requestedStop;
    int killed;

    PlayProcessSupervisor(Process process, PlayProcessSupervisorOptions options,
        Func<PlayProcessOutput, ValueTask>? output, Action<PlayProcessExit>? terminal)
    {
        this.process = process;
        this.options = options;
        this.terminal = terminal;
        stdout = PumpAsync(process.StandardOutput, PlayProcessStream.StandardOutput, output);
        stderr = PumpAsync(process.StandardError, PlayProcessStream.StandardError, output);
        completion = CompleteAsync();
    }

    /// <summary>Gets the operating system process identifier.</summary>
    public int ProcessId => process.Id;

    /// <summary>Gets whether the process has not yet exited; turns false before the terminal handler runs.</summary>
    public bool IsRunning => running;

    /// <summary>Completes once the process exits and both output streams have been drained.</summary>
    public Task<PlayProcessExit> Completion => completion;

    /// <summary>Marks the session as intentionally stopping before the caller sends its stop command.</summary>
    public void MarkStopRequested() => Interlocked.Exchange(ref requestedStop, 1);

    /// <summary>Starts a child process with asynchronous stdout and stderr readers.</summary>
    public static PlayProcessSupervisor Start(ProcessStartInfo startInfo, PlayProcessSupervisorOptions? options = null,
        Func<PlayProcessOutput, ValueTask>? output = null, Action<PlayProcessExit>? terminal = null)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        options ??= new PlayProcessSupervisorOptions();
        if (options.StopTimeout <= TimeSpan.Zero || options.KillTimeout <= TimeSpan.Zero ||
            options.OutputDrainTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Process timeouts must be positive.");
        }
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.UseShellExecute = false;
        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("The child process did not start.");
            }
            return new PlayProcessSupervisor(process, options, output, terminal);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    /// <summary>Requests a normal stop, then kills the child if it exceeds the configured bounds.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (completion.IsCompleted)
        {
            return;
        }
        MarkStopRequested();
        try
        {
            process.CloseMainWindow();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        if (await CompletesWithin(options.StopTimeout, cancellationToken).ConfigureAwait(false))
        {
            return;
        }
        Interlocked.Exchange(ref killed, 1);
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        await CompletesWithin(options.KillTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Requests bounded shutdown and releases process resources.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        try { await completion.WaitAsync(options.KillTimeout + options.OutputDrainTimeout).ConfigureAwait(false); }
        catch (TimeoutException) { }
        process.Dispose();
    }

    async Task<bool> CompletesWithin(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await completion.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    async Task PumpAsync(StreamReader reader, PlayProcessStream stream, Func<PlayProcessOutput, ValueTask>? output)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            for (var index = 0; index < count; index++)
            {
                var character = buffer[index];
                if (character == '\n')
                {
                    await EmitLineAsync(stream, line, output).ConfigureAwait(false);
                }
                else if (character != '\r')
                {
                    line.Append(character);
                    if (line.Length == MaximumLineLength)
                    {
                        await EmitLineAsync(stream, line, output).ConfigureAwait(false);
                    }
                }
            }
        }
        await EmitLineAsync(stream, line, output).ConfigureAwait(false);
    }

    static async Task EmitLineAsync(PlayProcessStream stream, StringBuilder line, Func<PlayProcessOutput, ValueTask>? output)
    {
        if (line.Length == 0)
        {
            return;
        }
        var text = line.ToString();
        line.Clear();
        if (output is null)
        {
            return;
        }
        try
        {
            await output(new PlayProcessOutput(stream, text)).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    async Task<PlayProcessExit> CompleteAsync()
    {
        await process.WaitForExitAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(stdout, stderr).WaitAsync(options.OutputDrainTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        catch (Exception)
        {
        }
        var exit = new PlayProcessExit(process.Id, process.ExitCode, Volatile.Read(ref killed) != 0,
            Volatile.Read(ref requestedStop) != 0);
        running = false;
        try
        {
            terminal?.Invoke(exit);
        }
        catch (Exception)
        {
        }
        return exit;
    }
}

/// <summary>Sets upper bounds for child shutdown escalation and output draining.</summary>
public sealed class PlayProcessSupervisorOptions(TimeSpan? stopTimeout = null, TimeSpan? killTimeout = null,
    TimeSpan? outputDrainTimeout = null)
{
    /// <summary>Gets the bound for graceful shutdown.</summary>
    public TimeSpan StopTimeout { get; } = stopTimeout ?? TimeSpan.FromSeconds(2);
    /// <summary>Gets the bound for process exit after a kill request.</summary>
    public TimeSpan KillTimeout { get; } = killTimeout ?? TimeSpan.FromSeconds(2);
    /// <summary>Gets the bound for draining redirected output after process exit.</summary>
    public TimeSpan OutputDrainTimeout { get; } = outputDrainTimeout ?? TimeSpan.FromSeconds(1);
}

/// <summary>Identifies a redirected child output stream.</summary>
public enum PlayProcessStream
{
    /// <summary>Standard output from the child process.</summary>
    StandardOutput,

    /// <summary>Standard error from the child process.</summary>
    StandardError
}

/// <summary>Contains one whole line (or a split part of a line longer than the cap) emitted by a supervised child process.</summary>
public sealed record PlayProcessOutput(PlayProcessStream Stream, string Line);

/// <summary>Describes the single terminal result for a supervised child process.</summary>
public sealed record PlayProcessExit(int ProcessId, int? ExitCode, bool WasKilled, bool WasRequestedStop);

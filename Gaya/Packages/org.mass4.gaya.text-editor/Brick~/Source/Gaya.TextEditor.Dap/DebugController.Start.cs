namespace Gaya.TextEditor.Dap;

public sealed partial class DebugController
{
    /// <summary>Starts debugging with a configuration: runs its task, starts its adapter and the program, and returns once the
    /// program runs or stops. Launch failures are written to the debug console and leave the controller idle.</summary>
    /// <param name="configuration">What to start.</param>
    public async Task StartAsync(LaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        CancellationToken cancellation;
        int generation;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (phase != DebugPhase.Idle)
            {
                return;
            }

            phase = DebugPhase.Starting;
            last = configuration;
            starting = new CancellationTokenSource();
            cancellation = starting.Token;
            generation = ++launchGeneration;
            status = $"Starting {configuration.Name}";
            console.Clear();
            shownInspectors = false;
        }

        panelRequests.Enqueue(DebugPanelIds.Console);
        Bump();
        try
        {
            await LaunchAsync(configuration, generation, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await FailAsync(generation, "Debugging was cancelled.").ConfigureAwait(false);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Could not start debugging {Configuration}", configuration.Name);
            await FailAsync(generation, error.Message).ConfigureAwait(false);
        }
    }

    /// <summary>Ends the session, or the start that is still going; does nothing while idle. The program is ended with it.</summary>
    public async Task StopAsync()
    {
        DebugSession? ending;
        Task cancelled;
        int generation;
        lock (gate)
        {
            if (phase == DebugPhase.Idle)
            {
                return;
            }

            phase = DebugPhase.Stopping;
            ending = session;
            generation = launchGeneration;
            cancelled = starting?.CancelAsync() ?? Task.CompletedTask;
            status = "Stopping";
        }

        Bump();
        await cancelled.ConfigureAwait(false);

        if (ending is not null)
        {
            await StopSessionAsync(ending).ConfigureAwait(false);
            await sessionEnd.ConfigureAwait(false);
        }

        Finish(ending, generation);
    }

    async Task StopSessionAsync(DebugSession ending)
    {
        try
        {
            try
            {
                await ending.StopAsync().ConfigureAwait(false);
            }
            finally
            {
                await ending.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error)
            when (error is DapException or OperationCanceledException or ObjectDisposedException)
        {
            logger.LogDebug(error, "The debug session did not end cleanly");
        }
    }

    /// <summary>Ends the session and starts it again with the same configuration.</summary>
    public async Task RestartAsync()
    {
        if (LastConfiguration is not { } configuration)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        await StartAsync(configuration).ConfigureAwait(false);
    }

    async Task LaunchAsync(LaunchConfiguration configuration, int generation, CancellationToken cancellation)
    {
        var definition = catalog.ForType(configuration.Type)
            ?? throw new InvalidOperationException($"No debug adapter named \"{configuration.Type}\" is installed.");
        var root = workspace.RootPath ?? string.Empty;
        var adapterConfiguration = definition.ResolveConfiguration(
            configuration.ToAdapterConfiguration(root), new DebugAdapterContext(workspace, logger));
        if (configuration.PreLaunchTask.Length > 0)
        {
            await RunTaskAsync(configuration.PreLaunchTask, cancellation).ConfigureAwait(false);
        }

        var launch = await definition.ResolveAsync(new DebugAdapterContext(workspace, logger), cancellation)
                .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"{definition.DisplayName} could not be started. Check that it is installed, then see the log.");
        var created = CreateSession(definition, launch, configuration, adapterConfiguration, generation, cancellation);
        Subscribe(created);
        await created.StartAsync(cancellation).ConfigureAwait(false);
        MarkStarted(created, configuration.Name, generation);
        Bump();
    }

    DebugSession CreateSession(DebugAdapterDefinition definition, ProcessLaunch launch,
        LaunchConfiguration configuration, JsonObject adapterConfiguration, int generation, CancellationToken cancellation)
    {
        DebugSession created;
        lock (gate)
        {
            cancellation.ThrowIfCancellationRequested();
            if (generation != launchGeneration || phase != DebugPhase.Starting)
            {
                throw new OperationCanceledException(cancellation);
            }

            var transport = StartAdapter(
                new DebugAdapterLaunch(launch.FileName, launch.Arguments, launch.WorkingDirectory, launch.Environment),
                line => logger.LogDebug("{Adapter}: {Line}", definition.DisplayName, line));
            created = new DebugSession(transport, new DebugSessionOptions
            {
                AdapterId = definition.Id,
                Start = configuration.IsAttach ? DebugStartKind.Attach : DebugStartKind.Launch,
                Configuration = adapterConfiguration,
            }, Breakpoints, ExceptionFilters, message => logger.LogDebug("{Message}", message));
            session = created;
        }

        return created;
    }

    void MarkStarted(DebugSession created, string name, int generation)
    {
        lock (gate)
        {
            if (generation == launchGeneration && ReferenceEquals(created, session)
                && phase == DebugPhase.Starting && created.State != DebugSessionState.Terminated)
            {
                phase = created.State == DebugSessionState.Stopped ? DebugPhase.Stopped : DebugPhase.Running;
                status = phase == DebugPhase.Stopped ? status : $"Debugging {name}";
            }
        }
    }

    async Task RunTaskAsync(string taskId, CancellationToken cancellation)
    {
        if (Tasks is null || Executor is null)
        {
            throw new InvalidOperationException($"The task \"{taskId}\" cannot run: this host has no tasks.");
        }

        var known = await Tasks.GetTasksAsync(cancellation).ConfigureAwait(false);
        var task = known.FirstOrDefault(candidate => candidate.Id == taskId)
            ?? throw new InvalidOperationException(
                $"The task \"{taskId}\" before launch is not defined in this workspace.");
        Log("console", $"Running {task.Label}");
        panelRequests.Enqueue(TaskCommands.PanelId);
        var result = await Executor.RunAsync(task, cancellation).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            var how = result.WasTerminated ? "was stopped" : $"failed with exit code {result.ExitCode}";
            throw new InvalidOperationException($"Debugging was not started because the task \"{task.Label}\" {how}.");
        }
    }

    void Subscribe(DebugSession created)
    {
        created.Stopped += stop => OnStopped(created, stop);
        created.Continued += _ => OnResumed(created);
        created.Output += output => OnOutput(created, output);
        created.Exited += code => OnExited(created, code);
        created.Terminated += reason => OnTerminated(created, reason);
    }

    async Task FailAsync(int generation, string message)
    {
        DebugSession? failed;
        lock (gate)
        {
            if (generation != launchGeneration)
            {
                return;
            }

            failed = session;
            AddConsoleLocked("important", message);
            panelRequests.Enqueue(DebugPanelIds.Console);
        }

        Bump();
        if (failed is not null)
        {
            await failed.DisposeAsync().ConfigureAwait(false);
        }

        Finish(failed, generation);
    }

    // Back to idle: what the session showed is dropped, the console stays to say what happened.
    void Finish(DebugSession? ended, int? generation = null)
    {
        lock (gate)
        {
            if ((generation.HasValue && generation != launchGeneration)
                || (ended is not null && !ReferenceEquals(ended, session)))
            {
                return;
            }

            session = null;
            starting?.Dispose();
            starting = null;
            phase = DebugPhase.Idle;
            status = string.Empty;
            ClearStopLocked();
        }

        RemoveRunToCursor();
        Bump();
    }


    void OnOutput(DebugSession source, DebugOutput output)
    {
        if (output.Category == "telemetry" || !ReferenceEquals(source, Session))
        {
            return;
        }

        Log(output.Category, output.Text.TrimEnd('\r', '\n'));
    }

    void OnExited(DebugSession source, int code)
    {
        if (ReferenceEquals(source, Session))
        {
            Log("console", $"The program exited with code {code}.");
        }
    }

    void OnTerminated(DebugSession source, string? reason)
    {
        if (!ReferenceEquals(source, Session))
        {
            return;
        }

        if (reason is not null)
        {
            Log("important", reason);
        }

        sessionEnd = EndedAsync(source);
    }

    async Task EndedAsync(DebugSession ended)
    {
        try
        {
            await ended.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is ObjectDisposedException or DapException)
        {
            logger.LogDebug(error, "The ended debug session failed to dispose");
        }

        Log("console", "Debugging ended.");
        Finish(ended);
    }
}

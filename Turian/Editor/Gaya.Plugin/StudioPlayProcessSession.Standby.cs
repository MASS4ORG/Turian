using System.IO.Pipes;
using System.Threading.Channels;
using Turian.Editor.Core.Play;

namespace Gaya.Plugin.Turian;

/// <summary>
/// Standby workers: a worker is launched and prepared ahead of Play, then waits for "start". Play only pays the scene
/// load and the first frame.
/// </summary>
public sealed partial class StudioPlayProcessSession
{
    const string SceneFileName = "scene.asset";
    static readonly TimeSpan WarmInterval = TimeSpan.FromSeconds(2);

    // Serializes launches, Play starts, warm-ups and stops, since none of them is safe against the others.
    readonly SemaphoreSlim playGate = new(1, 1);
    long? standbyFingerprint;
    long? failedFingerprint;
    long? lastSeenFingerprint;
    string? standbyProjectPath;
    string? standbyScenePath;

    // Set only while a launch runs, so Stop and Dispose can abort it instead of waiting for it.
    CancellationTokenSource? launchCancel;
    PeriodicTimer? warmTimer;
    Func<Task>? warm;
    Guid? warmedScene;
    CancellationTokenSource? warmLifetime;
    bool disposed;

    bool StandbyAlive => process is { IsRunning: true };

    /// <summary>Starts a worker against a serialized scene snapshot, reusing a live standby for the same project and snapshot.</summary>
    /// <param name="projectPath">The project folder the worker runs in.</param>
    /// <param name="sceneSnapshot">The serialized scene file the worker loads when it starts.</param>
    /// <param name="width">The frame width in pixels.</param>
    /// <param name="height">The frame height in pixels.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <param name="sceneId">The scene asset id, or null for a scene that is not an asset.</param>
    public async Task StartAsync(string projectPath, string sceneSnapshot, uint width = 1280, uint height = 720,
        CancellationToken cancellationToken = default, Guid? sceneId = null)
    {
        var started = await WithPlayGateAsync(cancellationToken, async () =>
        {
            if (IsActive)
            {
                return null;
            }
            if (!StandbyMatches(Path.GetFullPath(projectPath), Path.GetFullPath(sceneSnapshot)))
            {
                await StopCoreAsync(userRequested: true).ConfigureAwait(false);
                await LaunchAsync(projectPath, sceneSnapshot, cancellationToken, forPlay: true).ConfigureAwait(false);
            }
            return BeginPlay(width, height, sceneId, cancellationToken);
        }).ConfigureAwait(false);
        if (started is not null)
        {
            await started.ConfigureAwait(false);
        }
    }

    /// <summary>Captures the current edited scene, including unsaved scene changes, then starts the child.</summary>
    /// <param name="settings">The settings of the open project.</param>
    /// <param name="sceneJson">The serialized edited scene.</param>
    /// <param name="documentId">The document the session plays, if any.</param>
    /// <param name="sceneId">The scene asset id, or null.</param>
    /// <param name="width">The frame width in pixels.</param>
    /// <param name="height">The frame height in pixels.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    public async Task StartFromEditorAsync(SettingsService settings, string sceneJson,
        string? documentId = null, Guid? sceneId = null,
        uint width = 1280, uint height = 720, CancellationToken cancellationToken = default)
    {
        if (IsActive)
        {
            return;
        }
        var project = settings.Settings ?? throw new InvalidOperationException("No project is open.");
        ArgumentException.ThrowIfNullOrWhiteSpace(sceneJson);
        PlayingDocumentId = documentId;
        Starting?.Invoke();
        var started = await WithPlayGateAsync(cancellationToken,
            () => BeginFromEditorAsync(project, sceneJson, width, height, sceneId, cancellationToken)).ConfigureAwait(false);
        if (started is not null)
        {
            await started.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Keeps a standby worker ready for the project's current sources, or copies saved assets to the worker while Play
    /// runs. It does nothing when no project is open, and it never throws: a failed preparation is logged at Debug and
    /// not retried until the sources change.
    /// </summary>
    /// <param name="settings">The settings of the open project.</param>
    /// <param name="sceneId">The open scene, which the standby loads and draws once ahead of Play, or null.</param>
    public async Task WarmAsync(SettingsService settings, Guid? sceneId = null)
    {
        if (settings.Settings is not { } project)
        {
            return;
        }
        await playGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (playing)
            {
                projectInput?.SyncAssets();
            }
            else if (!disposed)
            {
                await WarmLockedAsync(project, sceneId).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            studio.LogDebug(error, "Play standby worker could not be prepared");
        }
        finally
        {
            playGate.Release();
        }
    }

    /// <summary>Starts the periodic warm-up that keeps a standby worker ready; further calls change nothing.</summary>
    /// <param name="settings">The settings of the open project.</param>
    /// <param name="isImporting">Whether assets are being imported, during which no worker is prepared.</param>
    /// <param name="openScene">The asset id of the open scene, or null.</param>
    public void KeepWarm(SettingsService settings, Func<bool> isImporting, Func<Guid?> openScene)
    {
        // shortcut: polls and re-syncs the sources every 2 s, use a file watcher if idle cost shows on large projects.
        if (warmTimer is not null || disposed)
        {
            return;
        }
        warmTimer = new PeriodicTimer(WarmInterval);
        warmLifetime = new CancellationTokenSource();
        warm = () => isImporting() ? Task.CompletedTask : WarmAsync(settings, openScene());
        _ = WarmLoopAsync(warm, warmTimer, warmLifetime.Token);
    }

    static async Task WarmLoopAsync(Func<Task> warm, PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await warm().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Stops the warm-up loop, aborts an in-flight launch and blocks later warm-ups; the caller stops any standby afterwards.
    void DisposeStandby()
    {
        disposed = true;
        launchCancel?.Cancel();
        warmLifetime?.Cancel();
        warmTimer?.Dispose();
        warmTimer = null;
    }

    /// <summary>Stops the worker that failed, unless a newer worker has been launched since.</summary>
    async Task StopIfGenerationAsync(long failedGeneration)
    {
        await playGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (generation == failedGeneration)
            {
                await StopCoreAsync(userRequested: false).ConfigureAwait(false);
            }
        }
        finally
        {
            playGate.Release();
        }
    }

    bool StandbyMatches(string projectPath, string scenePath) =>
        StandbyAlive && standbyProjectPath == projectPath && standbyScenePath == scenePath;

    async Task<T> WithPlayGateAsync<T>(CancellationToken cancellationToken, Func<Task<T>> action)
    {
        await playGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            playGate.Release();
        }
    }

    async Task WarmLockedAsync(IAppSettings project, Guid? sceneId)
    {
        if (projectInput is { } held && held.SourcePath != Path.GetFullPath(project.ProjectAbsoluteDir))
        {
            await StopCoreAsync(userRequested: true).ConfigureAwait(false);
        }
        var input = projectInput ??= PlayProjectInput.Prepare(project);
        var fingerprint = input.Sync();
        var previous = lastSeenFingerprint;
        lastSeenFingerprint = fingerprint;
        var scene = Path.Combine(input.ProjectPath, SceneFileName);
        if (StandbyAlive)
        {
            if (standbyFingerprint == fingerprint)
            {
                WarmScene(sceneId);
                return;
            }
            if (previous != fingerprint)
            {
                return;
            }
            // The same change on two calls: the standby loaded older sources, so replace it.
            await StopCoreAsync(userRequested: true).ConfigureAwait(false);
            input = projectInput ??= PlayProjectInput.Prepare(project);
            fingerprint = input.Fingerprint;
        }
        else if (previous != fingerprint || failedFingerprint == fingerprint)
        {
            // Wait for a second sighting before the first launch, and do not retry a failed launch.
            DeleteSnapshot();
            return;
        }

        try
        {
            await LaunchAsync(input.ProjectPath, scene, CancellationToken.None, forPlay: false).ConfigureAwait(false);
            standbyFingerprint = fingerprint;
            failedFingerprint = null;
            WarmScene(sceneId);
        }
        catch (Exception error)
        {
            failedFingerprint = fingerprint;
            studio.LogDebug(error, "Play standby worker could not start");
        }
    }

    // Once per worker and scene: the worker keeps what it loaded until it exits.
    void WarmScene(Guid? sceneId)
    {
        if (sceneId is null || sceneId == warmedScene)
        {
            return;
        }
        warmedScene = sceneId;
        _ = SendAsync("warm", objectId: sceneId);
    }

    async Task<Task?> BeginFromEditorAsync(IAppSettings project, string sceneJson, uint width, uint height,
        Guid? sceneId, CancellationToken cancellationToken)
    {
        if (IsActive)
        {
            return null;
        }
        // Stopping a standby clears the playing document, so the one this session plays is restored after each stop.
        var documentId = PlayingDocumentId;
        try
        {
            if (projectInput is { } held && held.SourcePath != Path.GetFullPath(project.ProjectAbsoluteDir))
            {
                await StopCoreAsync(userRequested: true).ConfigureAwait(false);
                PlayingDocumentId = documentId;
            }
            var input = projectInput ??= PlayProjectInput.Prepare(project);
            var fingerprint = input.Sync();
            var scene = Path.Combine(input.ProjectPath, SceneFileName);
            if (StandbyAlive && (standbyFingerprint != fingerprint || !StandbyMatches(input.ProjectPath, scene)))
            {
                // Stopping the standby disposes the input and its mirror lock, so the input is prepared again below.
                await StopCoreAsync(userRequested: true).ConfigureAwait(false);
                PlayingDocumentId = documentId;
                input = projectInput ??= PlayProjectInput.Prepare(project);
            }
            snapshotPath = scene;
            await File.WriteAllTextAsync(scene, sceneJson, cancellationToken).ConfigureAwait(false);
            if (!StandbyAlive)
            {
                await LaunchAsync(input.ProjectPath, scene, cancellationToken, forPlay: true).ConfigureAwait(false);
            }
            return BeginPlay(width, height, sceneId, cancellationToken);
        }
        catch
        {
            if (!StandbyAlive)
            {
                DeleteSnapshot();
            }
            throw;
        }
    }

    /// <summary>
    /// Spawns the worker, connects its pipe and waits for its "hello"; the worker then idles until "start".
    /// When <paramref name="forPlay"/> is set, the session is marked as playing right after spawn, so its output and
    /// exit are reported as Play output.
    /// </summary>
    async Task LaunchAsync(string projectPath, string sceneSnapshot, CancellationToken cancellationToken, bool forPlay)
    {
        if (string.IsNullOrWhiteSpace(workerPath) || !File.Exists(workerPath))
        {
            const string message = "Studio Play could not locate the Studio executable for its worker process.";
            studio.LogError("{Message}", message);
            throw new InvalidOperationException(message);
        }
        if (process is { } finished)
        {
            await finished.DisposeAsync().ConfigureAwait(false);
            process = null;
            await DisposePipeAsync().ConfigureAwait(false);
        }
        sessionId = Guid.NewGuid();
        lock (gate)
        {
            clipboardWrites.Clear();
        }
        warmedScene = null;
        generation++;
        sequence = 0;
        oversizedPatchLogged = false;
        controlSequence = 0;
        lastChildTimestamp = 0;
        latency.Reset();
        ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            latestFrame = null;
            stderrHead.Clear();
            stderrTail.Clear();
        }
        var pipeName = PipeName($"turian-play-{Environment.ProcessId}-{sessionId:N}", Path.GetTempPath());
        pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var launch = new CancellationTokenSource();
        launchCancel = launch;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, launch.Token);
        controls = Channel.CreateBounded<ControlMessage>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });

        var executable = Path.GetFullPath(workerPath);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetFullPath(projectPath),
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Assembly.GetEntryAssembly()?.Location
                ?? throw new InvalidOperationException("Could not locate the Studio assembly for its Play worker."));
        }
        start.ArgumentList.Add("--play-worker");
        start.ArgumentList.Add(Path.GetFullPath(projectPath));
        Add("--pipe", pipeName);
        Add("--scene", Path.GetFullPath(sceneSnapshot));
        Add("--session", sessionId.ToString("D"));
        Add("--generation", generation.ToString(CultureInfo.InvariantCulture));
        Add("--revision", "1");

        void Add(string key, string value)
        {
            start.ArgumentList.Add(key);
            start.ArgumentList.Add(value);
        }

        stopRequested = false;
        stopping = 0;
        transportFailure = null;
        try
        {
            process = PlayProcessSupervisor.Start(start, output: OnOutput, terminal: OnExit);
            if (forPlay)
            {
                playing = true;
                State = PlayState.Playing;
                Changed?.Invoke();
            }
            writerTask = WriteControlsAsync(pipe, controls.Reader, lifetime.Token);
            var connected = pipe.WaitForConnectionAsync(lifetime.Token);
            var completed = await Task.WhenAny(connected, process.Completion)
                .WaitAsync(TimeSpan.FromMinutes(2), lifetime.Token).ConfigureAwait(false);
            if (completed == process.Completion)
            {
                var exit = await process.Completion.ConfigureAwait(false);
                throw new InvalidOperationException($"The Play worker exited during startup (code {exit.ExitCode}).");
            }
            await connected.ConfigureAwait(false);
            reader = ReadAsync(pipe, lifetime.Token);
            await ready.Task.WaitAsync(TimeSpan.FromMinutes(2), lifetime.Token).ConfigureAwait(false);
        }
        catch
        {
            // An aborted launch was asked for by Stop or Dispose, so it is not reported as a crash.
            await StopCoreAsync(userRequested: launch.IsCancellationRequested).ConfigureAwait(false);
            throw;
        }
        finally
        {
            launchCancel = null;
        }
        standbyProjectPath = Path.GetFullPath(projectPath);
        standbyScenePath = Path.GetFullPath(sceneSnapshot);
    }

    /// <summary>Sends "start" to the prepared worker and returns the wait for its first frame, which runs outside the gate.</summary>
    Task BeginPlay(uint width, uint height, Guid? sceneId, CancellationToken cancellationToken)
    {
        var child = process ?? throw new InvalidOperationException("The Play worker was not launched.");
        var worker = generation;
        firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frame = firstFrame.Task;
        playing = true;
        State = PlayState.Playing;
        Changed?.Invoke();
        _ = SendAsync("start", x: width, y: height, objectId: sceneId);
        return AwaitFirstFrameAsync(frame, child, worker, cancellationToken);
    }

    async Task AwaitFirstFrameAsync(Task frame, PlayProcessSupervisor child, long worker,
        CancellationToken cancellationToken)
    {
        try
        {
            var completed = await Task.WhenAny(frame, child.Completion)
                .WaitAsync(TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
            if (completed == child.Completion)
            {
                var exit = await child.Completion.ConfigureAwait(false);
                throw new InvalidOperationException($"The Play worker exited during startup (code {exit.ExitCode}).");
            }
            await frame.ConfigureAwait(false);
        }
        catch
        {
            await StopIfGenerationAsync(worker).ConfigureAwait(false);
            throw;
        }
    }
}

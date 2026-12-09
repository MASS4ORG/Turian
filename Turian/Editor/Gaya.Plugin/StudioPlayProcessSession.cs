using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using Turian.Editor.Core.Play;

namespace Gaya.Plugin.Turian;

/// <summary>Owns the child process used by Studio Play.</summary>
public sealed class StudioPlayProcessSession : IDisposable, IAsyncDisposable
{
    // The first lines name the crash (a FailFast message comes first); the tail holds the frames that follow.
    const int StderrHeadLength = 10;
    const int StderrTailLength = 40;
    static readonly string[] ChildLevelPrefixes = ["crit: ", "fail: ", "warn: ", "info: ", "dbug: ", "trce: "];

    readonly ILogger logger;
    readonly string? workerPath;
    readonly object gate = new();
    readonly PlayInputLatency latency = new();
    readonly List<string> stderrHead = [];
    readonly Queue<string> stderrTail = new();
    NamedPipeServerStream? pipe;
    PlayProcessSupervisor? process;
    CancellationTokenSource? lifetime;
    Task? reader;
    Task? writerTask;
    Channel<ControlMessage>? controls;
    TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    StudioPlayFrame? latestFrame;
    PlayRuntimeResult? runtimeResult;
    string? runtimeError;
    long lastChildTimestamp;
    long sequence;
    long controlSequence;
    long generation;
    Guid sessionId;
    bool stopRequested;
    int stopping;
    Exception? transportFailure;
    string? snapshotPath;
    PlayProjectInput? projectInput;

    /// <summary>Creates a process session from the Studio executable path.</summary>
    public StudioPlayProcessSession(string? workerPath, ILogger logger)
    {
        this.workerPath = workerPath;
        this.logger = logger;
    }

    /// <summary>Gets whether a child session is active.</summary>
    public bool IsActive => process is { IsRunning: true };

    /// <summary>Gets whether the child has accepted the session.</summary>
    public bool IsReady { get; private set; }

    /// <summary>Gets the child transport state.</summary>
    public PlayState State { get; private set; } = PlayState.Stopped;

    /// <summary>Gets the current child session identifier.</summary>
    public Guid SessionId => sessionId;

    /// <summary>Gets the latest runtime hierarchy or Inspector command response.</summary>
    public PlayRuntimeResult? RuntimeResult => Volatile.Read(ref runtimeResult);

    /// <summary>Gets the rejection message for the last attempted runtime edit.</summary>
    public string? RuntimeError => Volatile.Read(ref runtimeError);

    /// <summary>Gets the document that launched the current session.</summary>
    public string? PlayingDocumentId { get; private set; }

    /// <summary>Gets the input-to-drawn-frame latency samples of the current session.</summary>
    public PlayInputLatency InputLatency => latency;

    /// <summary>Gets the newest child frame age, or an unbounded age before the first frame.</summary>
    public TimeSpan FrameAge => lastChildTimestamp == 0 ? TimeSpan.MaxValue
        : Stopwatch.GetElapsedTime(Volatile.Read(ref lastChildTimestamp));

    /// <summary>Raised when a new frame or terminal state arrives.</summary>
    public event Action? Changed;

    /// <summary>Raised before the scene snapshot and child process are prepared.</summary>
    public event Action? Starting;

    /// <summary>Starts a worker against a serialized scene snapshot.</summary>
    public async Task StartAsync(string projectPath, string sceneSnapshot, uint width = 1280, uint height = 720,
        CancellationToken cancellationToken = default, Guid? sceneId = null)
    {
        if (IsActive)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(workerPath) || !File.Exists(workerPath))
        {
            const string message = "Studio Play could not locate the Studio executable for its worker process.";
            logger.LogError("{Message}", message);
            throw new InvalidOperationException(message);
        }
        if (process is { } finished)
        {
            await finished.DisposeAsync().ConfigureAwait(false);
            process = null;
            await DisposePipeAsync().ConfigureAwait(false);
        }
        sessionId = Guid.NewGuid();
        generation++;
        sequence = 0;
        Volatile.Write(ref runtimeResult, null);
        Volatile.Write(ref runtimeError, null);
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
        var pipeName = $"turian-play-{Environment.ProcessId}-{sessionId:N}";
        pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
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
        Add("--width", width.ToString(CultureInfo.InvariantCulture));
        Add("--height", height.ToString(CultureInfo.InvariantCulture));
        if (sceneId is { } assetId)
        {
            Add("--scene-id", assetId.ToString("D"));
        }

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
            writerTask = WriteControlsAsync(pipe, controls.Reader, lifetime.Token);
            State = PlayState.Playing;
            Changed?.Invoke();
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
            await StopAsync(userRequested: false).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Captures the current edited scene, including unsaved scene changes, then starts the child.</summary>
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
        try
        {
            projectInput = PlayProjectInput.Prepare(project);
            snapshotPath = Path.Combine(projectInput.ProjectPath, "scene.asset");
            await File.WriteAllTextAsync(snapshotPath, sceneJson, cancellationToken).ConfigureAwait(false);
            await StartAsync(projectInput.ProjectPath, snapshotPath, width, height, cancellationToken, sceneId)
                .ConfigureAwait(false);
        }
        catch
        {
            DeleteSnapshot();
            throw;
        }
    }

    /// <summary>Gets the most recently received frame, replacing any older unconsumed frame.</summary>
    public StudioPlayFrame? TakeLatestFrame()
    {
        lock (gate)
        {
            var current = latestFrame;
            latestFrame = null;
            return current;
        }
    }

    /// <summary>Sends a pause or resume command to the child.</summary>
    public async Task SetPausedAsync(bool paused)
    {
        await SendAsync(paused ? "pause" : "resume").ConfigureAwait(false);
        State = paused ? PlayState.Paused : PlayState.Playing;
        Changed?.Invoke();
    }

    /// <summary>Advances one paused child frame.</summary>
    public Task StepAsync() => SendAsync("step");

    /// <summary>Requests an updated hierarchy from the child.</summary>
    public Task RequestRuntimeSnapshotAsync() => SendAsync("runtime-snapshot");

    /// <summary>Edits a child value only if it still matches the observed scene revision.</summary>
    public Task EditRuntimeAsync(long revision, Guid nodeId, Guid? componentId, string member, string jsonValue)
    {
        Volatile.Write(ref runtimeError, null);
        return SendAsync("runtime-edit", expectedSceneRevision: revision, objectId: nodeId, componentId: componentId,
            member: member, jsonValue: jsonValue);
    }

    /// <summary>Stops the child and releases all forwarded input.</summary>
    public Task StopAsync() => StopAsync(userRequested: true);

    async Task StopAsync(bool userRequested)
    {
        var current = process;
        if (Interlocked.Exchange(ref stopping, 1) != 0)
        {
            return;
        }
        if (current is null)
        {
            await DisposePipeAsync().ConfigureAwait(false);
            lifetime?.Dispose();
            lifetime = null;
            DeleteSnapshot();
            return;
        }
        stopRequested = userRequested;
        if (userRequested)
        {
            current.MarkStopRequested();
        }
        try
        {
            await SendAsync("stop").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Play child stop message could not be sent");
        }
        controls?.Writer.TryComplete();
        if (writerTask is not null)
        {
            try { await writerTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException)
            {
                logger.LogDebug(ex, "Play worker control writer did not drain before stop");
            }
        }
        process = null;
        try
        {
            await current.Completion.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        lifetime?.Cancel();
        if (reader is not null)
        {
            try
            {
                await reader.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        await DisposePipeAsync().ConfigureAwait(false);
        await current.DisposeAsync().ConfigureAwait(false);
        lifetime?.Dispose();
        lifetime = null;
        controls = null;
        writerTask = null;
        IsReady = false;
        State = PlayState.Stopped;
        PlayingDocumentId = null;
        DeleteSnapshot();
        Changed?.Invoke();
    }

    async ValueTask DisposePipeAsync()
    {
        if (pipe is not null)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
        pipe = null;
        lifetime?.Dispose();
        lifetime = null;
    }

    void DeleteSnapshot()
    {
        if (Interlocked.Exchange(ref snapshotPath, null) is { } path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Could not delete Play scene snapshot {Path}", path);
            }
        }
        try
        {
            Interlocked.Exchange(ref projectInput, null)?.Dispose();
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not delete Play project input snapshot");
        }
    }

    /// <summary>Releases all keys and buttons in the child.</summary>
    public Task ReleaseAllAsync() => SendAsync("release-all");

    /// <summary>Sends one normalized keyboard or pointer event.</summary>
    public Task SendInputAsync(string? key = null, bool? down = null, string? button = null,
        float? x = null, float? y = null, float? scroll = null) =>
        SendAsync("input", key, down, button, x, y, scroll);

    /// <summary>Asks the child to render at a new pixel size; the worker ignores sizes it cannot capture.</summary>
    public Task ResizeAsync(uint width, uint height) => SendAsync("resize", x: width, y: height);

    Task SendAsync(string kind, string? key = null, bool? down = null, string? button = null,
        float? x = null, float? y = null, float? scroll = null, long? expectedSceneRevision = null,
        Guid? objectId = null, Guid? componentId = null, string? member = null, string? jsonValue = null)
    {
        if (controls is not { } channel || !IsActive)
        {
            return Task.CompletedTask;
        }
        lock (gate)
        {
            var message = new ControlMessage(PlayWorkerProtocol.Version, kind, sessionId, generation, 1,
                ++controlSequence, key, down, button, x, y, scroll, expectedSceneRevision, objectId, componentId,
                member, jsonValue);
            if (channel.Writer.TryWrite(message))
            {
                if (kind == "input")
                {
                    latency.Sent(message.Sequence, Stopwatch.GetTimestamp());
                }
                return Task.CompletedTask;
            }
        }
        if (kind != "stop")
        {
            transportFailure = new IOException("Play worker control queue is full.");
            _ = StopAsync(userRequested: false);
        }
        return Task.CompletedTask;
    }

    static async Task WriteControlsAsync(Stream target, ChannelReader<ControlMessage> reader,
        CancellationToken cancellationToken)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        await foreach (var message in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(message, json);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            await PlayWorkerProtocol.WriteControlAsync(target, body, timeout.Token).ConfigureAwait(false);
        }
    }

    async Task ReadAsync(Stream source, CancellationToken cancellationToken)
    {
        try
        {
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var helloBytes = await PlayWorkerProtocol.ReadControlAsync(source, cancellationToken).ConfigureAwait(false);
            var hello = JsonSerializer.Deserialize<WorkerControl>(helloBytes, json)
                ?? throw new InvalidDataException("Play worker sent an empty handshake.");
            if (hello.Version != PlayWorkerProtocol.Version || hello.Kind != "hello" || hello.SessionId != sessionId
                || hello.Generation != generation || hello.ProjectRevision != 1 || hello.Sequence != 0)
            {
                throw new InvalidDataException("Play worker handshake does not match the active session.");
            }
            IsReady = true;
            Changed?.Invoke();
            ready.TrySetResult();
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await PlayWorkerProtocol.ReadServerMessageAsync(source, sessionId, generation, 1, sequence,
                    cancellationToken).ConfigureAwait(false);
                sequence = message.Sequence;
                if (message.RuntimeJson is { } runtimeJson)
                {
                    var result = JsonSerializer.Deserialize<PlayRuntimeResult>(runtimeJson, json)
                        ?? throw new InvalidDataException("The Play worker sent an empty runtime snapshot.");
                    Volatile.Write(ref runtimeResult, result);
                    if (!result.Accepted)
                    {
                        Volatile.Write(ref runtimeError, result.Error ?? "The runtime edit was rejected.");
                    }
                    Changed?.Invoke();
                    continue;
                }
                var next = message.Frame ?? throw new InvalidDataException("The Play worker sent an empty frame.");
                lock (gate)
                {
                    latestFrame = new StudioPlayFrame(next.Bgra, (uint)next.Width, (uint)next.Height,
                        next.CompletedTimestamp, Stopwatch.GetTimestamp(), next.AppliedInputSequence);
                }
                Volatile.Write(ref lastChildTimestamp, next.CompletedTimestamp);
                Changed?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            ready.TrySetException(ex);
            IsReady = false;
            State = PlayState.Stopped;
            if (!stopRequested)
            {
                transportFailure = ex;
                _ = StopAsync(userRequested: false);
            }
            Changed?.Invoke();
        }
    }

    ValueTask OnOutput(PlayProcessOutput output)
    {
        if (output.Stream == PlayProcessStream.StandardError)
        {
            lock (gate)
            {
                if (stderrHead.Count < StderrHeadLength)
                {
                    stderrHead.Add(output.Line);
                }
                else
                {
                    stderrTail.Enqueue(output.Line);
                    if (stderrTail.Count > StderrTailLength)
                    {
                        stderrTail.Dequeue();
                    }
                }
            }
        }
        logger.Log(ChildLogLevel(output), "{Line}", ChildMessage(output.Line));
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes the child logger's level prefix, since the mapped level already carries it.</summary>
    internal static string ChildMessage(string line)
    {
        var prefix = ChildLevelPrefixes.FirstOrDefault(candidate =>
            line.StartsWith(candidate, StringComparison.Ordinal));
        return prefix is null ? line : line[prefix.Length..];
    }

    /// <summary>Maps the console level prefix the child's logger writes to a log level, else falls back to its stream.</summary>
    internal static LogLevel ChildLogLevel(PlayProcessOutput output)
    {
        var line = output.Line;
        return line switch
        {
            _ when line.StartsWith("crit:", StringComparison.Ordinal) => LogLevel.Critical,
            _ when line.StartsWith("fail:", StringComparison.Ordinal) => LogLevel.Error,
            _ when line.StartsWith("warn:", StringComparison.Ordinal) => LogLevel.Warning,
            _ when line.StartsWith("info:", StringComparison.Ordinal) => LogLevel.Information,
            _ when line.StartsWith("dbug:", StringComparison.Ordinal) => LogLevel.Debug,
            _ when line.StartsWith("trce:", StringComparison.Ordinal) => LogLevel.Trace,
            _ => output.Stream == PlayProcessStream.StandardError ? LogLevel.Error : LogLevel.Information,
        };
    }

    void OnExit(PlayProcessExit exit)
    {
        DeleteSnapshot();
        if (!stopRequested)
        {
            string tail;
            lock (gate)
            {
                tail = string.Join(Environment.NewLine, stderrHead.Concat(stderrTail));
            }
            logger.LogError(transportFailure, "Play child exited unexpectedly (PID {ProcessId}, exit code {ExitCode}, "
                + "session {SessionId}, generation {Generation}, revision {ProjectRevision})\n{StderrTail}",
                exit.ProcessId, exit.ExitCode, sessionId, generation, 1, tail);
        }
        if (latency.Count > 0)
        {
            logger.LogInformation("Play input latency p95 {Milliseconds} over {Samples} samples",
                Math.Round(latency.P95Milliseconds(), 1), latency.Count);
        }
        IsReady = false;
        State = PlayState.Stopped;
        PlayingDocumentId = null;
        lock (gate)
        {
            latestFrame = null;
        }
        Changed?.Invoke();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public void Dispose() => StopAsync().GetAwaiter().GetResult();

    sealed record WorkerControl(int Version, string Kind, Guid SessionId, long Generation,
        long ProjectRevision, long Sequence, int ProcessId = 0);
    sealed record ControlMessage(int Version, string Kind, Guid SessionId, long Generation,
        long ProjectRevision, long Sequence, string? Key, bool? Down, string? Button, float? X, float? Y,
        float? Scroll, long? ExpectedSceneRevision, Guid? ObjectId, Guid? ComponentId, string? Member,
        string? JsonValue);
}

/// <summary>One validated child frame and its monotonic timing metadata.</summary>
/// <param name="Pixels">The raw premultiplied BGRA pixels.</param>
/// <param name="Width">The frame width.</param>
/// <param name="Height">The frame height.</param>
/// <param name="ChildTimestamp">The child's monotonic completion timestamp.</param>
/// <param name="ReceivedTimestamp">The monotonic timestamp at which Studio received the frame.</param>
/// <param name="AppliedInputSequence">The last input control sequence the child had applied before rendering the frame.</param>
public sealed record StudioPlayFrame(byte[] Pixels, uint Width, uint Height, long ChildTimestamp, long ReceivedTimestamp,
    long AppliedInputSequence);

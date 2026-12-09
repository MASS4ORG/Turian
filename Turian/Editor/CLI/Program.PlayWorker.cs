using System.IO.Pipes;
using System.Threading;
using System.Threading.Channels;
using Silk.NET.Input;

namespace Turian.Editor.CLI;

public static partial class Program
{
    static readonly JsonSerializerOptions WorkerJson = new(JsonSerializerDefaults.Web);

    // The child's pacing target; a loop iteration sleeps only for the time left in this budget.
    static readonly TimeSpan FrameBudget = TimeSpan.FromSeconds(1.0 / 60);

    static Command PlayWorkerCommand(Argument<FileSystemInfo> projectArg)
    {
        var pipeOption = new Option<string>("--pipe") { Required = true };
        var sceneOption = new Option<string>("--scene") { Required = true };
        var sessionOption = new Option<Guid>("--session") { Required = true };
        var generationOption = new Option<long>("--generation") { Required = true };
        var revisionOption = new Option<long>("--revision") { Required = true };
        var widthOption = new Option<uint>("--width") { DefaultValueFactory = _ => 1280 };
        var heightOption = new Option<uint>("--height") { DefaultValueFactory = _ => 720 };
        var sceneIdOption = new Option<string?>("--scene-id");
        var command = new Command("playworker", "Run one Studio Play session over a local named pipe")
        {
            projectArg, pipeOption, sceneOption, sessionOption, generationOption, revisionOption, widthOption, heightOption,
            sceneIdOption,
        };

        command.SetAction(async (result, cancellationToken) =>
        {
            // Studio locked the project's packages already; the worker never queries a registry.
            ProjectPackages.Offline = true;
            var width = result.GetValue(widthOption);
            var height = result.GetValue(heightOption);
            if (result.GetValue(sessionOption) == Guid.Empty || result.GetValue(generationOption) < 0 ||
                result.GetValue(revisionOption) < 0 || !PlayWorkerProtocol.IsValidDimensions(width, height))
            {
                throw new ArgumentException("Invalid Play worker session or frame dimensions.");
            }

            var settings = CreateSettings(result.GetValue(projectArg)!);
            ProjectSettingsLoader.LoadFromSources(settings, BuildProfiles.Active(settings)?.Profile);
            using var preparation = await PrepareProjectAsync(settings, reimport: true, loadUserCode: true,
                requireUserCode: true, forceImport: false)
                .ConfigureAwait(false);
            using var project = HeadlessProject.Open(settings, Log.Logger, withGraphics: true);
            var snapshotJson = File.ReadAllText(result.GetValue(sceneOption)!);
            var root = Serializer.LoadData<Node>(snapshotJson, project.Services.GetRequiredService<IAssetLoader>())
                ?? throw new InvalidDataException("The Play worker scene snapshot could not be loaded.");
            var sceneAsset = await LoadWorkerSceneAssetAsync(project, result.GetValue(sceneIdOption))
                .ConfigureAwait(false);
            using var editorServices = BuildWorkerEditorServices(project);
            var play = new PlayModeService(new HeadlessPlayHost(root, sceneAsset), project.Database, editorServices,
                Log.Logger);
            using var pipe = new NamedPipeClientStream(".", result.GetValue(pipeOption)!, PipeDirection.InOut,
                PipeOptions.Asynchronous);
            pipe.ConnectAsync(10_000, cancellationToken).GetAwaiter().GetResult();

            var session = result.GetValue(sessionOption);
            var generation = result.GetValue(generationOption);
            var revision = result.GetValue(revisionOption);
            if (!play.Start())
            {
                throw new InvalidOperationException("Play mode refused to start.");
            }

            var capture = CreateWorkerCapture(project, play, width, height);
            WriteWorkerControl(pipe, new WorkerControl(PlayWorkerProtocol.Version, "hello", session, generation, revision, 0,
                Environment.ProcessId)).GetAwaiter().GetResult();
            var controls = Channel.CreateBounded<WorkerControl>(new BoundedChannelOptions(64)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true,
            });
            using var controlStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var readTask = ReadWorkerControls(pipe, controls.Writer, session, generation, revision, controlStop.Token);
            var frames = Channel.CreateBounded<WorkerFrame>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true,
            });
            using var outputLock = new SemaphoreSlim(1, 1);
            var outputSequence = new long[1];
            var writeTask = WriteWorkerFrames(pipe, frames.Reader, session, generation, revision, outputLock,
                outputSequence, cancellationToken);
            long frameSequence = 0;
            long appliedInputSequence = 0;
            long sceneRevision = 0;
            Node? trackedRoot = null;
            var trackedStructure = 0;
            var renderOnce = false;
            var stop = false;
            try
            {
                while (!stop && play.IsActive && !cancellationToken.IsCancellationRequested)
                {
                    var frameStart = Stopwatch.GetTimestamp();
                    if (writeTask.IsFaulted)
                    {
                        throw new IOException("Play worker frame pipe failed.", writeTask.Exception);
                    }
                    // The ticker clears input edges itself while playing, so only a paused session needs a manual clear.
                    if (play.State != PlayState.Playing)
                    {
                        play.Input.NewFrame();
                    }
                    if (play.PlayRoot is { } structureRoot)
                    {
                        var structure = PlayRuntimeState.StructureSignature(structureRoot);
                        if (!ReferenceEquals(structureRoot, trackedRoot) || structure != trackedStructure)
                        {
                            trackedRoot = structureRoot;
                            trackedStructure = structure;
                            sceneRevision = checked(sceneRevision + 1);
                        }
                    }
                    var stepped = false;
                    while (controls.Reader.TryRead(out var control))
                    {
                        switch (control.Kind)
                        {
                            case "pause": play.Input.Clear(); play.Pause(); break;
                            case "resize":
                                if (PlayWorkerProtocol.TryReadDimensions(control.X, control.Y, out var resizedWidth,
                                        out var resizedHeight) && (resizedWidth != width || resizedHeight != height))
                                {
                                    capture.Dispose();
                                    width = resizedWidth;
                                    height = resizedHeight;
                                    capture = CreateWorkerCapture(project, play, width, height);
                                    renderOnce = true;
                                }
                                break;
                            case "resume": play.Resume(); break;
                            case "step":
                                if (play.State == PlayState.Paused)
                                {
                                    play.StepFrame();
                                    stepped = true;
                                }
                                break;
                            case "stop":
                            case "release-all": play.Input.Clear(); stop = control.Kind == "stop"; break;
                            case "input":
                                ApplyWorkerInput(play.Input, control);
                                appliedInputSequence = control.Sequence;
                                break;
                            case "runtime-snapshot":
                                try
                                {
                                    var snapshot = PlayRuntimeState.Capture(play.PlayRoot!, sceneRevision);
                                    WriteWorkerRuntime(pipe, new PlayRuntimeResult(true, null, snapshot), session,
                                        generation, revision, outputSequence, outputLock, cancellationToken);
                                }
                                catch (Exception error) when (error is not OperationCanceledException)
                                {
                                    Log.Logger.LogWarning(error, "Runtime Inspector snapshot failed; game continues.");
                                }
                                break;
                            case "runtime-edit":
                                try
                                {
                                    var command = new PlayRuntimeCommand(session, generation, revision,
                                        control.ExpectedSceneRevision ?? -1, control.Sequence,
                                        control.ObjectId ?? Guid.Empty, control.ComponentId, control.Member ?? "",
                                        control.JsonValue ?? "");
                                    var editResult = PlayRuntimeState.Apply(play.PlayRoot!, sceneRevision, command,
                                        out sceneRevision);
                                    renderOnce |= editResult.Accepted;
                                    WriteWorkerRuntime(pipe, editResult, session, generation, revision, outputSequence,
                                        outputLock, cancellationToken);
                                }
                                catch (Exception error) when (error is not OperationCanceledException)
                                {
                                    Log.Logger.LogWarning(error, "Runtime Inspector edit failed; game continues.");
                                }
                                break;
                        }
                    }

                    if (AdvanceWorkerFrame(play, stepped || renderOnce, (root, delta) =>
                    {
                        capture.Render(root, delta, play.ActiveCamera);
                        var image = capture.ReadPixels();
                        frames.Writer.TryWrite(new WorkerFrame(++frameSequence, Stopwatch.GetTimestamp(), image,
                            appliedInputSequence));
                    }))
                    {
                        renderOnce = false;
                    }

                    if (controls.Reader.Completion.IsCompleted)
                    {
                        stop = true;
                    }
                    var remaining = FrameBudget - Stopwatch.GetElapsedTime(frameStart);
                    if (remaining > TimeSpan.Zero)
                    {
                        Thread.Sleep(remaining);
                    }
                }
            }
            finally
            {
                play.Input.Clear();
                play.Stop();
                controlStop.Cancel();
                controls.Writer.TryComplete();
                frames.Writer.TryComplete();
                capture.Dispose();
            }

            if (controls.Reader.Completion.Exception is { } controlError)
            {
                throw new IOException("Play worker control pipe failed.", controlError);
            }
            readTask.GetAwaiter().GetResult();
            writeTask.GetAwaiter().GetResult();
            return 0;
        });
        return command;
    }

    static ISceneCapture CreateWorkerCapture(HeadlessProject project, PlayModeService play, uint width, uint height) =>
        project.Renderer!.CreateCapture(project.Device!, project.Database,
            new SceneCaptureOptions(width, height) { Services = play.Services, Input = play.Input, Playing = true });

    static async Task<Asset?> LoadWorkerSceneAssetAsync(HeadlessProject project, string? sceneId)
    {
        if (sceneId is null)
        {
            return null;
        }
        if (!Guid.TryParse(sceneId, out var assetId))
        {
            throw new ArgumentException("Invalid Play worker scene id.");
        }
        return await project.Services.GetRequiredService<IAssetLoader>().LoadAsync<Asset>(assetId)
            .ConfigureAwait(false);
    }

    static ServiceProvider BuildWorkerEditorServices(HeadlessProject project)
    {
        var services = new ServiceCollection().AddSingleton<IAppSettings>(project.Settings);
        if (project.Device is not null)
        {
            _ = services.AddSingleton(project.Device);
        }
        return services.BuildServiceProvider();
    }

    static async Task ReadWorkerControls(Stream pipe, ChannelWriter<WorkerControl> controls, Guid session,
        long generation, long revision, CancellationToken cancellationToken)
    {
        try
        {
            long previousSequence = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                var bytes = await PlayWorkerProtocol.ReadControlAsync(pipe, cancellationToken).ConfigureAwait(false);
                var message = JsonSerializer.Deserialize<WorkerControl>(bytes, WorkerJson)
                    ?? throw new InvalidDataException("Empty Play worker control message.");
                if (message.Version != PlayWorkerProtocol.Version || message.SessionId != session ||
                    message.Generation != generation || message.ProjectRevision != revision ||
                    message.Sequence <= previousSequence || message.Kind is not ("pause" or "resume" or "step" or "stop"
                        or "release-all" or "input" or "runtime-snapshot" or "runtime-edit" or "resize"))
                {
                    throw new InvalidDataException("Invalid Play worker control message.");
                }
                previousSequence = message.Sequence;
                await controls.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            controls.TryComplete();
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidDataException
            or JsonException or ChannelClosedException)
        {
            controls.TryComplete(error);
        }
    }

    static async Task WriteWorkerFrames(Stream pipe, ChannelReader<WorkerFrame> frames, Guid session,
        long generation, long revision, SemaphoreSlim outputLock, long[] outputSequence,
        CancellationToken cancellationToken)
    {
        await foreach (var frame in frames.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            await outputLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await PlayWorkerProtocol.WriteFrameAsync(pipe, session, generation, revision,
                    Interlocked.Increment(ref outputSequence[0]),
                    frame.CompletedTimestamp, frame.Image.Width, frame.Image.Height, frame.Image.Pixels,
                    frame.AppliedInputSequence, cancellationToken).ConfigureAwait(false);
            }
            finally { outputLock.Release(); }
        }
    }

    static void WriteWorkerRuntime(Stream pipe, object response, Guid session, long generation, long revision,
        long[] outputSequence, SemaphoreSlim outputLock, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(response, WorkerJson);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        outputLock.Wait(timeout.Token);
        try
        {
            PlayWorkerProtocol.WriteRuntimeAsync(pipe, session, generation, revision,
                Interlocked.Increment(ref outputSequence[0]), payload,
                timeout.Token).GetAwaiter().GetResult();
        }
        finally { outputLock.Release(); }
    }

    /// <summary>
    /// Renders the frame, then ticks it while playing. Render must come first: the ticker clears input edges at the end
    /// of Tick, and the game UI reads them while rendering.
    /// </summary>
    /// <returns>Whether a frame was rendered.</returns>
    internal static bool AdvanceWorkerFrame(PlayModeService play, bool renderRequested, Action<Node, double> render)
    {
        var playing = play.State == PlayState.Playing;
        var rendered = false;
        if ((playing || renderRequested) && play.PlayRoot is { } root)
        {
            render(root, playing ? 1.0 / 60 : play.FixedDeltaTime);
            rendered = true;
        }
        if (playing)
        {
            HeadlessPlay.TickFrame(play, realtime: true);
        }
        return rendered;
    }

    static void ApplyWorkerInput(BufferedInputSource input, WorkerControl control)
    {
        if (control.Key is { } key && Enum.TryParse<Key>(key, ignoreCase: true, out var parsedKey))
        {
            if (control.Down == true)
            {
                input.PushKeyDown(parsedKey);
            }
            else if (control.Down == false)
            {
                input.PushKeyUp(parsedKey);
            }
        }
        if (control.Button is { } button && Enum.TryParse<MouseButton>(button, ignoreCase: true, out var parsedButton))
        {
            if (control.Down == true)
            {
                input.PushMouseDown(parsedButton);
            }
            else if (control.Down == false)
            {
                input.PushMouseUp(parsedButton);
            }
        }
        if (control.X is { } x && control.Y is { } y)
        {
            input.PushMouseMove(new Vector2(x, y));
        }
        if (control.Scroll is { } scroll)
        {
            input.PushMouseScroll(scroll);
        }
    }

    static Task WriteWorkerControl(Stream pipe, WorkerControl message) =>
        PlayWorkerProtocol.WriteControlAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(message, WorkerJson));

    sealed record WorkerFrame(long Sequence, long CompletedTimestamp, RasterImage Image, long AppliedInputSequence);
    sealed record WorkerControl(int Version, string Kind, Guid SessionId, long Generation,
        long ProjectRevision, long Sequence, int ProcessId = 0, string? Key = null, bool? Down = null,
        string? Button = null, float? X = null, float? Y = null, float? Scroll = null, int? ExitCode = null,
        long? ExpectedSceneRevision = null, Guid? ObjectId = null, Guid? ComponentId = null,
        string? Member = null, string? JsonValue = null);
}

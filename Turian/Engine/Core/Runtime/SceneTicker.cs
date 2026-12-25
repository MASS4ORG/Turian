namespace Turian.Engine.Core;

/// <summary>
/// Drives the frames of every loaded scene through the game-loop phases, in order:
/// <list type="number">
/// <item><see cref="GameLoopPhase.BeginFrame"/>: scenes start and input actions are read.</item>
/// <item>
/// Between zero and <see cref="SimulationClock.MaxTicksPerFrame"/> fixed ticks, as the clock's accumulator allows,
/// each running <see cref="Component.OnFixedUpdate"/>, <see cref="GameLoopPhase.FixedTick"/>,
/// <see cref="GameLoopPhase.FixedCommit"/>, a destroy flush and <see cref="GameLoopPhase.TickCompleted"/>.
/// </item>
/// <item><see cref="GameLoopPhase.AfterFixedTicks"/>, once, with the presentation alpha.</item>
/// <item><see cref="Component.OnUpdate"/> then <see cref="GameLoopPhase.Update"/>.</item>
/// <item><see cref="Component.OnLateUpdate"/> then <see cref="GameLoopPhase.LateUpdate"/>.</item>
/// <item>A destroy flush, <see cref="GameLoopPhase.EndFrame"/>, then a requested session restart.</item>
/// </list>
/// <para>
/// The ticker is deliberately render-agnostic so that the standalone runtime, the Studio's in-editor play mode and
/// the CLI share the exact same update semantics; <see cref="Compose"/> builds it the same way for each of them.
/// </para>
/// </summary>
/// <remarks>
/// Instances are not thread-safe and are expected to be driven from a single loop thread.
/// </remarks>
/// <param name="sceneManager">The scene manager whose loaded scenes should be ticked.</param>
/// <param name="clock">The session's authoritative clock, or a fresh clock with default settings.</param>
public sealed class SceneTicker(ISceneManager sceneManager, SimulationClock? clock)
{
    internal static readonly SceneIndex.Category CallbackNodes = new(static node =>
    {
        if (Node.OverridesFrameCallbacks(node.GetType())) { return true; }
        const Component.FrameCallbacks anyCallback = Component.FrameCallbacks.Update |
            Component.FrameCallbacks.LateUpdate | Component.FrameCallbacks.FixedUpdate;
        foreach (var component in node.Components)
        {
            if (!component.IsStarted || component.Overrides(anyCallback)) { return true; }
        }

        return false;
    });

    /// <summary>Creates a scene driver with a fresh simulation clock using default timing settings.</summary>
    public SceneTicker(ISceneManager sceneManager) : this(sceneManager, null) { }

    /// <summary>The default fixed-update interval, in seconds.</summary>
    public const double FixedTimestep = 1.0 / 60.0;

    static readonly ConditionalWeakTable<Component, HashSet<string>> FailedCallbacks = [];

    readonly ISceneManager sceneManager =
        sceneManager ?? throw new ArgumentNullException(nameof(sceneManager));

    // Per-frame pass state is reused so a frame does not allocate in proportion to the node count.
    readonly List<Node> roots = [];
    List<Node>? nodeBuffer = [];
    Action<long, double>? fixedTick;
    Action? completedTick;
    IReadOnlyList<IFixedTickSystem> systems = [];
    InputActionService? actions;
    SimulationSession? simulation;
    DataAssetSession? dataAssets;
    double frameDeltaTime;
    double frameUnscaledDeltaTime;
    double alpha;

    /// <summary>
    /// Builds the ticker a running game uses from its composed services: its scene manager, clock, scheduler, input
    /// source and <see cref="IFixedTickSystem"/> services, driving <paramref name="lifetimes"/>. The standalone
    /// runtime and play mode, and through play mode the CLI, all build their ticker here.
    /// </summary>
    /// <param name="services">The game's composed services.</param>
    /// <param name="lifetimes">The game's lifetimes, whose subsystems run in each phase.</param>
    public static SceneTicker Compose(IServiceProvider services, GameLifetimes lifetimes)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(lifetimes);
        return new SceneTicker(services.GetRequiredService<ISceneManager>(),
            services.GetRequiredService<SimulationClock>())
        {
            Async = services.GetRequiredService<GameLoopScheduler>(),
            Lifetimes = lifetimes,
            Systems = [.. services.GetServices<IFixedTickSystem>()],
            InputSource = services.GetService<IInputSource>(),
        };
    }

    /// <summary>The authoritative fixed-tick clock shared with the running game's services.</summary>
    public SimulationClock Clock { get; } = clock ?? new SimulationClock();

    /// <summary>The gameplay scheduler owned by this running session.</summary>
    public GameLoopScheduler Async { get; init; } = new();

    /// <summary>Receives component callback failures before logging; a strict host can rethrow to fail a test.</summary>
    public Action<Exception>? ComponentException { get; init; }

    /// <summary>
    /// Gameplay assets whose worker events drain in <see cref="GameLoopPhase.FixedCommit"/>, after the session's own
    /// <see cref="DataAssetSession"/> subsystem when that is a different instance.
    /// </summary>
    [Obsolete("The session's DataAssetSession subsystem drains in GameLoopPhase.FixedCommit; register it with AddSubsystem instead. Removed in the next major release.")]
    public DataAssetSession? DataAssets
    {
        get => dataAssets;
        init => dataAssets = value;
    }

    /// <summary>
    /// The game's lifetimes: their subsystems run in each <see cref="GameLoopPhase"/>, and a requested session restart
    /// applies once the frame ends.
    /// </summary>
    public GameLifetimes? Lifetimes { get; init; }

    /// <summary>
    /// An authoritative world sharing this driver's clock, ticked at the start of
    /// <see cref="GameLoopPhase.FixedCommit"/> and published at the start of <see cref="GameLoopPhase.TickCompleted"/>.
    /// </summary>
    [Obsolete("Register the session with AddSimulationLoop, which drives it in GameLoopPhase.FixedCommit and TickCompleted. Removed in the next major release.")]
    public SimulationSession? Simulation
    {
        get => simulation;
        init => simulation = value;
    }

    /// <summary>
    /// Systems run in every fixed tick after the components and before the lifetimes' subsystems, in list order, and
    /// presented in <see cref="GameLoopPhase.AfterFixedTicks"/> in the same order. <see cref="Compose"/> fills it
    /// from the <see cref="IFixedTickSystem"/> services; a hand-built ticker lists its own.
    /// </summary>
    public IReadOnlyList<IFixedTickSystem> Systems
    {
        get => systems;
        init => systems = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Multiplier for simulation time. Zero freezes elapsed game time, but still polls input and runs updates with zero delta.
    /// </summary>
    public double TimeScale
    {
        get => Clock.TimeScale;
        set => Clock.TimeScale = value;
    }

    /// <summary>Seconds advanced by this ticker after applying <see cref="TimeScale"/>.</summary>
    public double ElapsedSeconds { get; private set; }

    /// <summary>Seconds passed to this ticker before applying <see cref="TimeScale"/>.</summary>
    public double UnscaledElapsedSeconds { get; private set; }

    /// <summary>Gets the input source advanced once per tick, or <c>null</c> when input is not routed.</summary>
    public IInputSource? InputSource { get; init; }

    /// <summary>
    /// Whether each tick ends the input frame. A host that draws the interface after the tick turns this off and calls
    /// <see cref="IInputSource.NewFrame"/> once it has drawn, so the interface sees the same presses as gameplay.
    /// </summary>
    public bool EndsInputFrame { get; set; } = true;

    /// <summary>
    /// Action maps recomputed at the start of every frame, before the <see cref="GameLoopPhase.BeginFrame"/>
    /// subsystems.
    /// </summary>
    [Obsolete("Register the actions with AddInputActions, which reads them in GameLoopPhase.BeginFrame. Removed in the next major release.")]
    public InputActionService? Actions
    {
        get => actions;
        init => actions = value;
    }

    /// <summary>
    /// Advances every loaded scene by <paramref name="deltaTime"/> unscaled seconds.
    /// Runs fixed steps within the clock's frame budget, retaining backlog, then a single variable and late pass.
    /// </summary>
    /// <param name="deltaTime">Unscaled time elapsed since the previous tick, in seconds.</param>
    public void Tick(double deltaTime)
    {
        if (!double.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime), "Delta time must be finite and non-negative.");
        }

        var unscaledDeltaTime = deltaTime;
        var scaledDeltaTime = Clock.IsPaused ? 0d : deltaTime * TimeScale;
        if (!double.IsFinite(scaledDeltaTime))
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime), "Scaled delta time must be finite.");
        }

#if !TURIAN_NO_CPU_MARKERS
        using var recording = PlayerProfile?.BeginFrame() ?? default;
        using var sample = Profiler.Sample("Scene Tick");
#endif
        using var asyncContext = Async.EnterContext();
        Async.BeginFrame(scaledDeltaTime, unscaledDeltaTime);
        UnscaledElapsedSeconds += deltaTime;
        ElapsedSeconds += scaledDeltaTime;
        BeginFrame(scaledDeltaTime, unscaledDeltaTime);

        // The clock owns the accumulator, the catch-up cap and dropped backlog; the phases only see the ticks it runs.
        Clock.AdvanceWithCompletion(unscaledDeltaTime, fixedTick ??= RunFixedTick,
            completedTick ??= PublishCompletedTick);

        FinishFrame();
    }

#if !TURIAN_NO_CPU_MARKERS
    internal PlayerProfileRecorder? PlayerProfile { get; set; }
#endif

    /// <summary>
    /// Advances every loaded scene by exactly one frame, running a single fixed step
    /// regardless of the accumulator or time scale. Used by the editor's frame-step control.
    /// </summary>
    public void StepFrame() => StepFrame(Clock.FixedDeltaTime);

    /// <summary>Runs one fixed tick and one presentation frame with an explicit presentation delta.</summary>
    /// <param name="deltaTime">The delta time to report to the update callbacks, in seconds.</param>
    public void StepFrame(double deltaTime)
    {
        if (!double.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime), "Delta time must be finite and non-negative.");
        }

#if !TURIAN_NO_CPU_MARKERS
        using var sample = Profiler.Sample("Scene Step");
#endif
        using var asyncContext = Async.EnterContext();
        Async.BeginFrame(deltaTime, deltaTime);
        ElapsedSeconds += deltaTime;
        BeginFrame(deltaTime, deltaTime);

        Clock.Step(fixedTick ??= RunFixedTick);
        PublishCompletedTick();
        FinishFrame();
    }

    /// <summary>Discards accumulated fixed-step time, e.g. after resuming from a pause.</summary>
    public void ResetAccumulator() => Clock.ResetAccumulator();

    void BeginFrame(double deltaTime, double unscaledDeltaTime)
    {
#if !TURIAN_NO_CPU_MARKERS
        using var sample = Profiler.Sample("Begin Frame");
#endif
        frameDeltaTime = deltaTime;
        frameUnscaledDeltaTime = unscaledDeltaTime;
        sceneManager.EnsureScenesStarted();
        actions?.Update();
        RunPhase(GameLoopPhase.BeginFrame, FrameTime());
        CollectRoots();
    }

    // The presentation part of a frame, shared by Tick and StepFrame.
    void FinishFrame()
    {
        alpha = Math.Clamp(Clock.AccumulatorSeconds / Clock.FixedDeltaTime, 0d, 1d);
        var time = FrameTime();
        var deltaTime = (float)frameDeltaTime;
#if !TURIAN_NO_CPU_MARKERS
        using (Profiler.Sample("Interpolate"))
#endif
        {
            foreach (var system in systems)
            {
                system.AfterFixedTicks(alpha);
            }
            RunPhase(GameLoopPhase.AfterFixedTicks, time);
        }
#if !TURIAN_NO_CPU_MARKERS
        using (Profiler.Sample("Update"))
#endif
        {
            RunUpdate(deltaTime);
            RunPhase(GameLoopPhase.Update, time);
            Async.DrainUpdate();
        }
#if !TURIAN_NO_CPU_MARKERS
        using (Profiler.Sample("Late Update"))
#endif
        {
            RunLateUpdate(deltaTime);
            RunPhase(GameLoopPhase.LateUpdate, time);
            Async.DrainLateUpdate();
        }

        // Destruction requested by the presentation phases (update, late update, their async continuations) leaves
        // here, before the frame is rendered. It cannot wait for the next fixed tick's flush: a paused clock, a zero
        // time scale or a fast frame runs no tick, and the node would be drawn and updated after it was destroyed.
#if !TURIAN_NO_CPU_MARKERS
        using (Profiler.Sample("End Frame"))
#endif
        {
            FlushDestroyed();
            RunPhase(GameLoopPhase.EndFrame, time);
            Lifetimes?.ApplyPendingRestart();
            if (EndsInputFrame)
            {
                InputSource?.NewFrame();
            }
        }
    }

    LoopTime FrameTime() => new(Clock.TickIndex, frameDeltaTime, frameUnscaledDeltaTime, alpha);

    void RunPhase(GameLoopPhase phase, in LoopTime time) => Lifetimes?.Host.Run(phase, in time);

    void CollectRoots()
    {
        roots.Clear();
        roots.Add(sceneManager.PersistentRoot);
        foreach (var scene in sceneManager.LoadedScenes)
        {
            roots.Add(scene.RootNode);
        }
    }

    void RunFixedTick(long tick, double interval)
    {
#if !TURIAN_NO_CPU_MARKERS
        using var sample = Profiler.Sample("Fixed Tick");
#endif
        var world = simulation;
        if (world is not null && !ReferenceEquals(world.Clock, Clock))
        {
            throw new InvalidOperationException("The scene and simulation must share one clock.");
        }

        var time = new LoopTime(tick, interval, interval, 0d);
        RunFixedUpdate((float)interval);
        foreach (var system in systems)
        {
#if !TURIAN_NO_CPU_MARKERS
            using var systemSample = Profiler.IsRecording ? Profiler.Sample(system.GetType().Name) : default;
#endif
            system.FixedTick(tick, interval);
        }

        RunPhase(GameLoopPhase.FixedTick, time);
        world?.RunTick(tick, interval);
        RunPhase(GameLoopPhase.FixedCommit, time);
        if (dataAssets is { } assets && !ReferenceEquals(assets, Lifetimes?.DataAssets))
        {
            assets.Drain();
        }

        // Destruction requested during this tick leaves with it, before the next catch-up tick. Waiting for the
        // frame-end flush would let a node destroyed in tick n run in tick n + 1 only on frames that catch up, so
        // the simulation would depend on the frame rate.
        FlushDestroyed();
    }

    // Applies the destructions requested since the last boundary, root by root in scene order. Fixed-tick requests flush
    // with their tick, so how many catch-up ticks a frame runs cannot change when a destroyed node leaves.
    void FlushDestroyed()
    {
        foreach (var root in roots)
        {
            root.FlushDestroyQueue();
        }
    }

    void PublishCompletedTick()
    {
        simulation?.PublishCompletedTick();
        RunPhase(GameLoopPhase.TickCompleted,
            new LoopTime(Clock.TickIndex, Clock.FixedDeltaTime, Clock.FixedDeltaTime, 0d));
        Async.CompleteFixedStep(Clock.FixedDeltaTime);
    }

    void RunFixedUpdate(float fixedDeltaTime)
    {
        var nodes = RentActiveNodes();
        foreach (var node in nodes)
        {
            node.OnFixedUpdate(fixedDeltaTime);
            var components = node.Components;
            for (var i = 0; i < components.Count; i++)
            {
                var component = components[i];
                if (!component.IsActive || !component.Overrides(Component.FrameCallbacks.FixedUpdate))
                {
                    continue;
                }

                try
                {
                    component.OnFixedUpdate(fixedDeltaTime);
                }
                catch (Exception ex)
                {
                    LogComponentException(component, nameof(Component.OnFixedUpdate), ex);
                }

                i = IndexAfterCallback(components, component, i);
            }
        }

        ReturnActiveNodes(nodes);
    }

    void RunUpdate(float deltaTime)
    {
        var nodes = RentActiveNodes();
        foreach (var node in nodes)
        {
            node.OnUpdate(deltaTime);
            var components = node.Components;
            for (var i = 0; i < components.Count; i++)
            {
                var component = components[i];
                if (!component.IsActive || (component.IsStarted && !component.Overrides(Component.FrameCallbacks.Update)))
                {
                    continue;
                }

                try
                {
                    component.EnsureStarted();
                    component.OnUpdate(deltaTime);
                }
                catch (Exception ex)
                {
                    LogComponentException(component, nameof(Component.OnUpdate), ex);
                }

                i = IndexAfterCallback(components, component, i);
            }

        }

        ReturnActiveNodes(nodes);
    }

    void RunLateUpdate(float deltaTime)
    {
        var nodes = RentActiveNodes();
        foreach (var node in nodes)
        {
            node.OnLateUpdate(deltaTime);
            var components = node.Components;
            for (var i = 0; i < components.Count; i++)
            {
                var component = components[i];
                if (!component.IsActive || !component.Overrides(Component.FrameCallbacks.LateUpdate))
                {
                    continue;
                }

                try
                {
                    component.OnLateUpdate(deltaTime);
                }
                catch (Exception ex)
                {
                    LogComponentException(component, nameof(Component.OnLateUpdate), ex);
                }

                i = IndexAfterCallback(components, component, i);
            }
        }

        ReturnActiveNodes(nodes);
    }

    /// <summary>
    /// Returns the index the pass continues after, because a callback may add components or remove its own or an
    /// earlier one; a removed current component resumes at the slot it vacated.
    /// </summary>
    static int IndexAfterCallback(ComponentCollection components, Component current, int index)
    {
        if (index < components.Count && ReferenceEquals(components[index], current))
        {
            return index;
        }

        for (var i = 0; i < components.Count; i++)
        {
            if (ReferenceEquals(components[i], current))
            {
                return i;
            }
        }

        return index - 1;
    }

    /// <summary>
    /// Logs a script's exception and lets the frame go on. One faulty component
    /// must not stop every other script or tear down the game loop. Each component and callback is
    /// reported once, since a callback that throws usually throws on every frame.
    /// </summary>
    void LogComponentException(Component component, string callback, Exception ex)
    {
        ComponentException?.Invoke(ex);
        if (!FailedCallbacks.GetOrCreateValue(component).Add(callback))
        {
            return;
        }

        Log.Logger.LogError(ex, "{Component} on {Node} threw in {Callback}",
            component.GetType().Name, component.Node?.Name, callback);
    }

    /// <summary>
    /// Materialises, at the start of a pass, the active nodes of every root that have frame callbacks or unstarted
    /// components, depth-first in hierarchy order, so that lifecycle callbacks may add or remove nodes without
    /// invalidating the iteration. The scene index supplies them, so steady frames do not walk the hierarchy. The reused
    /// buffer is taken while a pass runs, so a re-entrant tick gets its own list.
    /// </summary>
    List<Node> RentActiveNodes()
    {
        var nodes = nodeBuffer ?? [];
        nodeBuffer = null;
        foreach (var root in roots)
        {
            if (!root.IsActive)
            {
                continue;
            }

            foreach (var node in root.EnsureSceneIndex().Nodes(CallbackNodes))
            {
                if (node.IsActiveInHierarchy)
                {
                    nodes.Add(node);
                }
            }
        }

        return nodes;
    }

    void ReturnActiveNodes(List<Node> nodes)
    {
        nodes.Clear();
        nodeBuffer = nodes;
    }
}

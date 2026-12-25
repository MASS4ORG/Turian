using Microsoft.Extensions.DependencyInjection;

namespace Turian.Engine.Core;

/// <summary>
/// The frame loop of a windowed player, apart from the window it runs in: ticks the game, composites the interface
/// overlay and renders each loaded scene's primary camera, through the callbacks the window and renderer supply.
/// </summary>
/// <param name="runtime">The running game.</param>
/// <param name="presenter">The interface package's presenter, or <c>null</c> without one.</param>
/// <param name="framebufferSize">Reads the window's framebuffer size in pixels.</param>
/// <param name="setOverlay">Hands the renderer the texture composited over this frame.</param>
/// <param name="renderScene">Renders one scene root through one camera.</param>
/// <param name="close">Closes the window, ending the player's loop.</param>
public sealed class PlayerFrames(
    GameRuntime runtime,
    IUiPresenter? presenter,
    Func<Int2> framebufferSize,
    Action<Texture?> setOverlay,
    Action<double, ICamera, Node> renderScene,
    Action close) : IDisposable
{
    /// <summary>Creates the interface presenter of an installed interface package, marked as playing.</summary>
    /// <param name="factory">The interface package's factory, or <c>null</c> when none is installed.</param>
    /// <param name="vulkan">The device interface textures are created on.</param>
    /// <param name="input">Input for interface controls.</param>
    /// <param name="services">The running game's services.</param>
    /// <returns>The presenter, or <c>null</c> without an interface package.</returns>
    public static IUiPresenter? CreatePresenter(IUiPresenterFactory? factory, Vulkan vulkan, IInputSource input,
        IServiceProvider services)
    {
        if (factory?.Create(vulkan, input, services) is not { } created)
        {
            return null;
        }

        created.IsPlaying = true;
        return created;
    }

    /// <summary>Sets the world-panel source used for the scene currently being rendered.</summary>
    public Action<Func<WorldUiFrame, IReadOnlyList<WorldUiQuad>>?>? SetWorldUiSource { get; set; }

    bool paused;
    bool resumed;
    SafeAreaService? safeArea;

    /// <summary>
    /// Gets or sets whether the game is paused because its surface is lost: frames neither tick nor render, and the
    /// first frame after resuming ticks with no elapsed time, so the paused interval never reaches the game.
    /// </summary>
    public bool Paused
    {
        get => paused;
        set
        {
            if (paused == value)
            {
                return;
            }

            resumed = !value;
            paused = value;
            runtime.Services.GetService<ApplicationLifetime>()?.SetPaused(value);
        }
    }

    /// <summary>
    /// Runs one frame: closes the window once the game quits, otherwise ticks it, then renders the overlay and
    /// every loaded root with its primary camera. Does nothing else while <see cref="Paused"/>.
    /// </summary>
    /// <param name="deltaTime">Seconds since the previous frame.</param>
    public void Frame(double deltaTime)
    {
        if (Application.QuitToken.IsCancellationRequested)
        {
            close();
            return;
        }

        if (Paused)
        {
            return;
        }

        if (resumed)
        {
            resumed = false;
            deltaTime = 0;
        }

        // Before the tick, so gameplay casting rays in a scene's first update already sees the real aspect.
        var size = framebufferSize();
        SizeCameras(size);
        runtime.Ticker.EndsInputFrame = false; // The interface below still needs this frame's presses.
        try
        {
            runtime.Ticker.Tick(deltaTime);
            RenderOverlay(deltaTime);

            // One camera per root: all draw to the same swapchain image.
            foreach (var root in Roots())
            {
                if (CameraComponent.FindPrimary(root) is { } camera)
                {
                    Size(camera, size); // It may have appeared during this tick.
                    try
                    {
                        SetWorldUiSource?.Invoke(presenter is null
                            ? null
                            : frame => presenter.RenderWorldPanels(root, frame));
                        renderScene(deltaTime, camera, root);
                    }
                    finally
                    {
                        SetWorldUiSource?.Invoke(null);
                    }
                }
            }
        }
        finally
        {
            runtime.Ticker.InputSource?.NewFrame();
        }
    }

    /// <summary>
    /// Gives every loaded camera the framebuffer size at once. <see cref="Frame"/> already does so each frame; player
    /// launchers shipped in platform bricks call this one.
    /// </summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    public void Resize(int width, int height) => SizeCameras(new Int2(width, height));

    /// <summary>Quits the game on Escape.</summary>
    /// <param name="key">The key pressed.</param>
    public static void KeyPressed(Key key)
    {
        if (key == Key.Escape)
        {
            Application.Quit();
        }
    }

    /// <summary>Releases the interface presenter.</summary>
    public void Dispose()
    {
        runtime.Ticker.Async.Dispose();
        presenter?.Dispose();
    }

    void RenderOverlay(double deltaTime)
    {
        var size = framebufferSize();
        safeArea ??= runtime.Services.GetService<SafeAreaService>();
        safeArea?.SetScreen(size);
        if (presenter is null || size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        var scenes = runtime.Scenes;
        var root = scenes.ActiveScene?.RootNode ?? scenes.PersistentRoot;
        setOverlay(presenter.TryRenderOverlay(root, size.X, size.Y, (float)deltaTime));
    }

    // Every frame rather than on window resize only: scenes load and cameras spawn at any time.
    void SizeCameras(Int2 size)
    {
        foreach (var root in Roots())
        {
            foreach (var node in root.EnsureSceneIndex().Nodes(SceneIndex.For<CameraComponent>()))
            {
                if (node.GetComponent<CameraComponent>() is { } camera)
                {
                    Size(camera, size);
                }
            }
        }
    }

    static void Size(CameraComponent camera, Int2 size)
    {
        // A minimized window has no aspect; the camera keeps its last one.
        if (size.X > 0 && size.Y > 0)
        {
            camera.Resize((uint)size.X, (uint)size.Y);
        }
    }

    IEnumerable<Node> Roots() =>
        runtime.Scenes.LoadedScenes.Select(static s => s.RootNode).Prepend(runtime.Scenes.PersistentRoot);
}

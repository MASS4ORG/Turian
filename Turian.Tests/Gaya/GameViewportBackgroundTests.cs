namespace Turian.Tests;

/// <summary>Checks that the Game view clears with the scene camera's background, as the built game does.</summary>
[Collection(SerialTests.Name)]
public sealed class GameViewportBackgroundTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    /// <summary>
    /// The game preview clears with the camera's light blue default and follows live edits of it; the Scene view's
    /// sky preference does not reach it.
    /// </summary>
    [Fact]
    public void GamePreviewUsesTheCameraBackground()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var assets = new AssetManager();
        var database = new AssetDatabase();
        var tree = new SceneTreeController(assets, new SettingsService(), null!, Substitute.For<IAssetLoader>(),
            Substitute.For<ISceneManager>(), database);
        var root = new Node();
        var camera = new CameraComponent();
        root.AddComponent(camera);
        typeof(SceneTreeController).GetField("sceneRoot", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(tree, root);
        using var services = new ServiceCollection().BuildServiceProvider();
        var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), database, services, NullLogger.Instance);
        var preferences = new EditorCameraSettings();
        using var viewport = new GameViewport(fixture.Vulkan, database, tree, play, NullLogger.Instance, preferences);
        var gui = new Gui { Input = Substitute.For<IInputHandler>() };
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        var font = Font.FromFamilyName("sans-serif", 14);
        InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
        var viewer = (SceneViewerService)typeof(GameViewport).GetField("service", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(viewport)!;
        Assert.Equal((Vector4)camera.BackgroundColor, viewer.ClearColor);
        Assert.False(viewer.CollectStatistics);
        Assert.DoesNotContain(Descendants(gui.RootNode!), node => node.Id.Contains("statistics"));
        Assert.Equal("", (string?)typeof(GameViewport).GetField("failure", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(viewport) ?? "");
        var pixels = new byte[viewer.Width * viewer.Height * 4];
        viewer.CopyPixels(pixels);
        Assert.True(pixels[0] > pixels[1]);
        Assert.True(pixels[1] > pixels[2]);
        Assert.InRange(pixels[0], (byte)240, (byte)255);
        preferences.View.EmptySkyColor = new Vector3(0.9f, 0f, 0f);
        camera.BackgroundColor = new Color(0.1f, 0.2f, 0.3f);
        InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
        Assert.Equal(new Vector4(0.1f, 0.2f, 0.3f, 1f), viewer.ClearColor);
        viewer.CopyPixels(pixels);
        Assert.True(pixels[0] > pixels[1]);
        Assert.True(pixels[1] > pixels[2]);
        var imageField = typeof(GameViewport).GetField("frame", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var previousFrame = imageField.GetValue(viewport);
        typeof(SceneTreeController).GetField("sceneRoot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(tree, new Node());
        InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
        Assert.Same(previousFrame, imageField.GetValue(viewport));
    }

    /// <summary>An unavailable rendering device leaves the rest of the Studio frame usable.</summary>
    [Fact]
    public void MissingDeviceKeepsTheWorkbenchRenderable()
    {
        var database = new AssetDatabase();
        var tree = new SceneTreeController(new AssetManager(), new SettingsService(), null!,
            Substitute.For<IAssetLoader>(), Substitute.For<ISceneManager>(), database);
        using var services = new ServiceCollection().BuildServiceProvider();
        var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), database, services, NullLogger.Instance);
        using var viewport = new GameViewport(null!, database, tree, play, NullLogger.Instance);
        var gui = new Gui { Input = Substitute.For<IInputHandler>() };
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        var font = Font.FromFamilyName("sans-serif", 14);
        InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
        Assert.Equal("Game rendering is unavailable — see the log.",
            typeof(GameViewport).GetField("failure", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewport));
        InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
    }

    static IEnumerable<LayoutNode> Descendants(LayoutNode node) =>
        new[] { node }.Concat(node.Children.SelectMany(Descendants));

    /// <summary>The playing viewport still forwards pointer input and releases its buttons when paused.</summary>
    [Fact]
    public void PlayingViewportKeepsPointerInputIndependentOfKeyboardCapture()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var database = new AssetDatabase();
        var tree = new SceneTreeController(new AssetManager(), new SettingsService(), null!,
            Substitute.For<IAssetLoader>(), Substitute.For<ISceneManager>(), database);
        var root = new Node();
        root.AddComponent(new CameraComponent());
        root.Awake(null);
        var host = Substitute.For<IPlaySceneHost>();
        host.CurrentSceneRoot.Returns(root);
        var settings = new AppSettings { ProjectAbsoluteDir = Path.GetTempPath() };
        using var services = new ServiceCollection().AddSingleton<IAppSettings>(settings).BuildServiceProvider();
        var play = new PlayModeService(host, database, services, NullLogger.Instance);
        using var viewport = new GameViewport(fixture.Vulkan, database, tree, play, NullLogger.Instance);
        var input = Substitute.For<IInputHandler>();
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        var font = Font.FromFamilyName("sans-serif", 14);

        try
        {
            Assert.True(play.Start("en"));
            input.MousePosition.Returns(new Vector2(10, 10));
            input.MouseWheelDelta.Returns(2f);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
            Assert.Equal(new Vector2(10, 10), play.Input.MousePosition);
            Assert.Equal(2f, play.Input.MouseScrollDelta);
            Assert.True(play.Input.IsMouseButtonDown(SilkMouseButton.Left));

            play.Pause();
            InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
            Assert.False(play.Input.IsMouseButtonDown(SilkMouseButton.Left));
        }
        finally
        {
            play.Stop();
        }
    }

    /// <summary>A forwarded click can unload its scene during rendering without crashing the Game view.</summary>
    [Fact]
    public void ForwardedClickCanLoadSingleSceneDuringAnInFlightFrame()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var database = new AssetDatabase();
        var content = new MemoryContentDirectory();
        var nextSceneId = Guid.NewGuid();
        var package = new OapWriter();
        var replacement = new Node { Name = "Next scene" };
        replacement.AddComponent(new CameraComponent());
        package.Add(nextSceneId, Encoding.UTF8.GetBytes(Serializer.Serialize(replacement)), "next.scene");
        package.SetManifest("""{"name":"game"}""");
        content.Add("Content/game.oap", package.Serialize());
        database.LoadRuntimeCatalog(content);
        database.Assets[nextSceneId] = new AssetRecord
        {
            AssetId = nextSceneId,
            AssetTypeName = typeof(Prefab).FullName!,
            SourceRelativePath = "Assets/next.scene",
            PrimaryContentKey = AssetRecord.CreatePrimaryContentKey(nextSceneId),
            ImportedRelativePath = "Content/game.oap",
            StorageKind = AssetStorageKind.Oap,
        };
        var tree = new SceneTreeController(new AssetManager(), new SettingsService(), null!,
            Substitute.For<IAssetLoader>(), Substitute.For<ISceneManager>(), database);
        var root = new Node();
        var cameraNode = new Node();
        var camera = new CameraComponent();
        cameraNode.AddComponent(camera);
        root.Children.Add(cameraNode);
        cameraNode.Parent = root;
        root.Awake(null);
        var host = Substitute.For<IPlaySceneHost>();
        host.CurrentSceneRoot.Returns(root);
        using var services = new ServiceCollection().BuildServiceProvider();
        var play = new PlayModeService(host, database, services, NullLogger.Instance);
        using var viewport = new GameViewport(fixture.Vulkan, database, tree, play, NullLogger.Instance);
        var input = Substitute.For<IInputHandler>();
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        var font = Font.FromFamilyName("sans-serif", 14);
        var presenter = Substitute.For<IUiPresenter>();
        var handledClick = false;
        Task<LoadedScene>? load = null;
        CameraComponent? playingCamera = null;
        presenter.TryRenderOverlay(Arg.Any<Node>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<float>())
            .Returns(_ =>
            {
                if (load is null && play.Input.WasMouseButtonPressed(SilkMouseButton.Left))
                {
                    handledClick = true;
                    var sceneManager = play.Services!.GetRequiredService<ISceneManager>();
                    load = sceneManager.LoadSceneAsync(nextSceneId, LoadSceneMode.Single);
                }
                return null;
            });

        try
        {
            Assert.True(play.Start("en"));
            playingCamera = Assert.IsType<CameraComponent>(play.ActiveCamera);
            var servicesField = typeof(GameViewport).GetField("uiServices", BindingFlags.Instance | BindingFlags.NonPublic)!;
            servicesField.SetValue(viewport, play.Services);
            typeof(GameViewport).GetField("uiPresenter", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(viewport, presenter);
            InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
            var viewer = (SceneViewerService)typeof(GameViewport).GetField("service",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewport)!;
            Assert.True(viewer.FrameRendered);
            input.MousePosition.Returns(new Vector2(100, 80));
            input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
            Assert.True(handledClick);
            Assert.NotNull(load);
            Assert.True(load.IsCompletedSuccessfully);
            Assert.Null(playingCamera.Node);
            Assert.False(viewer.FrameRendered);
            Assert.Null(typeof(GameViewport).GetField("failure", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(viewport));
            play.Tick(1d / 60d);
            Assert.Equal("Next scene", play.PlayRoot?.Name);
            Assert.IsType<CameraComponent>(play.ActiveCamera);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
            InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
            Assert.True(viewer.FrameRendered);
        }
        finally
        {
            play.Stop();
        }
    }
}

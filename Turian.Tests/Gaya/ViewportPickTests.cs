namespace Turian.Tests;

/// <summary>Checks that a viewport click reaches the pickers editor bricks contribute before the host acts on it.</summary>
[Collection(SerialTests.Name)]
public sealed class ViewportPickTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    /// <summary>A handled Scene click leaves the selection alone; an unhandled one still picks, here clearing it.</summary>
    [Fact]
    public void SceneClickGoesToThePickersBeforeTheScenePick()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var assets = new AssetManager();
        var database = new AssetDatabase();
        var loader = Substitute.For<IAssetLoader>();
        var tree = new SceneTreeController(assets, new SettingsService(), null!, loader,
            Substitute.For<ISceneManager>(), database);
        var inspector = new NodeInspectorController(assets);
        using var undo = new UndoService(tree, inspector, assets, loader);
        var scene = new Prefab { Id = Guid.NewGuid(), RelativePath = "Assets/scene.prefab" };
        assets.OpenAsset(scene);
        tree.OpenAsset(scene);
        var root = new Node();
        var node = new Node { Position = new Vector3(0, 1, 0), Parent = root };
        root.Children.Add(node);
        SetSceneRoot(tree, root);
        using var services = new ServiceCollection().BuildServiceProvider();
        var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), database, services, NullLogger.Instance);
        using var build = new BuildManager(new AppSettings(), NullLogger.Instance);
        var catalog = new ViewportPickerCatalog();
        var settings = new EditorCameraSettings();
        using var viewport = new SceneViewport(fixture.Vulkan, database, tree, inspector,
            new GizmoDrawerCatalog(build), play, settings, NullLogger.Instance, undo,
            new LocaleService("en"), pickers: catalog);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(960, 540));
        var font = Font.FromFamilyName("sans-serif", 14);
        Frame();
        inspector.Select(node);
        viewport.Gizmo.Mode = TransformGizmoMode.Select;
        var handled = new RecordingPicker(true);
        var registration = catalog.Add(handled);

        input.IsKeyDown(GKey.LeftShift).Returns(true);
        Click(new Vector2(100, 100));

        var pick = Assert.Single(handled.Picks);
        Assert.Same(root, pick.Root);
        Assert.Equal(ViewportPickSource.Scene, pick.Source);
        Assert.Equal(new Vector2(100, 100), pick.Position);
        Assert.Equal(new Vector2(960, 540), pick.ViewportSize);
        Assert.True(pick.Additive);
        Assert.False(pick.Toggle);
        Assert.Equal([node], inspector.SelectedNodes);

        Assert.True(settings.Gizmos.ShowOverlay);
        settings.Gizmos.ShowOverlay = false;
        Click(new Vector2(100, 100));
        Assert.Equal(2, handled.Picks.Count);
        Assert.Null(handled.Picks[1].Presenter);
        var viewer = (SceneViewerService)typeof(SceneViewport)
            .GetField("service", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewport)!;
        Assert.Null(viewer.OverlaySource!(960, 540, 0f));
        Assert.NotNull(viewer.WorldUiSource);

        registration.Dispose();
        input.IsKeyDown(GKey.LeftShift).Returns(false);
        Click(new Vector2(100, 100));

        Assert.Equal(2, handled.Picks.Count);
        Assert.Empty(inspector.SelectedNodes);

        void Click(Vector2 at)
        {
            input.MousePosition.Returns(at);
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            Frame();
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
            Frame();
        }

        void Frame() => InspectorFormsRenderingTests.Frame(gui, surface, font, current =>
        {
            using (current.Node(960, 540, "viewport").Enter())
            {
                viewport.Render(current);
            }
        });
    }

    /// <summary>While nothing plays, a Game click reaches the pickers; a drag does not.</summary>
    [Fact]
    public void GameClickReachesThePickersWhileStopped()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var assets = new AssetManager();
        var database = new AssetDatabase();
        var tree = new SceneTreeController(assets, new SettingsService(), null!, Substitute.For<IAssetLoader>(),
            Substitute.For<ISceneManager>(), database);
        var root = new Node();
        root.AddComponent(new CameraComponent());
        SetSceneRoot(tree, root);
        using var services = new ServiceCollection().BuildServiceProvider();
        var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), database, services, NullLogger.Instance);
        var catalog = new ViewportPickerCatalog();
        var picker = new RecordingPicker(false);
        catalog.Add(picker);
        using var viewport = new GameViewport(fixture.Vulkan, database, tree, play, NullLogger.Instance,
            pickers: catalog);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        var font = Font.FromFamilyName("sans-serif", 14);
        Frame();

        input.IsKeyDown(GKey.LeftControl).Returns(true);
        Click(new Vector2(30, 40), new Vector2(30, 40));

        var pick = Assert.Single(picker.Picks);
        Assert.Same(root, pick.Root);
        Assert.Equal(ViewportPickSource.Game, pick.Source);
        Assert.Equal(new Vector2(30, 40), pick.Position);
        Assert.True(pick.ViewportSize.X >= 320 && pick.ViewportSize.Y >= 200);
        Assert.True(pick.Toggle);
        Assert.False(pick.Additive);

        Click(new Vector2(30, 40), new Vector2(80, 90));
        Assert.Single(picker.Picks);

        void Click(Vector2 press, Vector2 release)
        {
            input.MousePosition.Returns(press);
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            Frame();
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
            input.MousePosition.Returns(release);
            Frame();
            input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
            Frame();
        }

        void Frame() => InspectorFormsRenderingTests.Frame(gui, surface, font, viewport.Render);
    }

    static void SetSceneRoot(SceneTreeController tree, Node root) =>
        typeof(SceneTreeController).GetField("sceneRoot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(tree, root);

    sealed class RecordingPicker(bool handles) : IViewportPicker
    {
        public List<ViewportPick> Picks { get; } = [];

        public bool TryPick(ViewportPick pick)
        {
            Picks.Add(pick);
            return handles;
        }
    }
}

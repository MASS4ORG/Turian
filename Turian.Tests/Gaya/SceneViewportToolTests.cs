namespace Turian.Tests;

/// <summary>Checks how the Scene viewport shares the pointer with the tools editor bricks contribute.</summary>
[Collection(SerialTests.Name)]
public sealed class SceneViewportToolTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    /// <summary>A capturing tool owns the left drag, while other buttons and declined presses work as before.</summary>
    [Fact]
    public void ActiveToolOwnsTheLeftDragUntilItEnds()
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
        SetSceneRoot(root);
        using var services = new ServiceCollection().BuildServiceProvider();
        var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), database, services, NullLogger.Instance);
        using var build = new BuildManager(new AppSettings(), NullLogger.Instance);
        var catalog = new ViewportToolCatalog();
        var settings = new EditorCameraSettings();
        using var viewport = new SceneViewport(fixture.Vulkan, database, tree, inspector,
            new GizmoDrawerCatalog(build), play, settings, NullLogger.Instance, undo, tools: catalog);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(960, 540));
        var font = Font.FromFamilyName("sans-serif", 14);
        Frame();
        inspector.Select(node);
        var viewer = (SceneViewerService)typeof(SceneViewport)
            .GetField("service", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewport)!;
        var tool = new RecordingTool();
        var registration = catalog.Add(tool);

        // Press, drag and release reach the tool; the selection and camera stay.
        settings.Gizmos.Visible = false;
        settings.Grid.Visible = false;
        var camera = viewer.Camera.Position;
        input.IsKeyDown(GKey.LeftShift).Returns(true);
        Press(new Vector2(100, 100));
        Move(new Vector2(200, 200));
        Release();
        input.IsKeyDown(GKey.LeftShift).Returns(false);
        Assert.Equal([ViewportToolPhase.Pressed, ViewportToolPhase.Dragged, ViewportToolPhase.Released], tool.Gesture);
        Assert.All(tool.Pointers.Where(p => p.Phase != ViewportToolPhase.Hover), p =>
        {
            Assert.NotNull(p.Ray);
            Assert.Same(root, p.Root);
            Assert.True(p.Shift);
            Assert.False(p.Control);
        });
        Assert.Equal([node], inspector.SelectedNodes);
        Assert.Equal(camera, viewer.Camera.Position);
        Assert.False(viewport.Gizmo.IsDragging);

        // Escape ends a captured gesture early; the rest of the drag stays consumed.
        var before = tool.Pointers.Count;
        Press(new Vector2(100, 100));
        input.IsKeyPressed(GKey.Escape).Returns(true);
        Move(new Vector2(150, 150));
        input.IsKeyPressed(GKey.Escape).Returns(false);
        Release();
        Assert.Equal([ViewportToolPhase.Pressed, ViewportToolPhase.Cancelled],
            tool.Pointers.Skip(before).Select(p => p.Phase).Where(p => p != ViewportToolPhase.Hover));
        Assert.Equal([node], inspector.SelectedNodes);
        Assert.False(undo.CanUndo);
        Assert.Single(viewer.Gizmos.WorldLines);

        // Outside the viewport there is no ray, and a visible transform gizmo is neither drawn nor hit.
        input.MousePosition.Returns(new Vector2(-1));
        Frame();
        Assert.Equal(ViewportToolPhase.Hover, tool.Pointers[^1].Phase);
        Assert.Null(tool.Pointers[^1].Ray);
        settings.Gizmos.Visible = true;
        input.MousePosition.Returns(new Vector2(419, 224));
        Frame();
        Assert.Equal(TransformGizmoAxis.None, viewport.Gizmo.Axis);

        // Right drag still looks around.
        var yaw = viewer.Camera.Yaw;
        input.IsMouseButtonPressed(GMouseButton.Right).Returns(true);
        input.IsMouseButtonDown(GMouseButton.Right).Returns(true);
        Frame();
        input.IsMouseButtonPressed(GMouseButton.Right).Returns(false);
        Move(new Vector2(480, 224));
        input.IsMouseButtonDown(GMouseButton.Right).Returns(false);
        Frame();
        Assert.NotEqual(yaw, viewer.Camera.Yaw);

        // Suspending mid-drag cancels once, and the rest of the gesture stays consumed.
        tool.Pointers.Clear();
        Press(new Vector2(100, 100));
        viewport.Suspend();
        viewport.Suspend();
        Frame();
        Release();
        Assert.Equal([ViewportToolPhase.Pressed, ViewportToolPhase.Cancelled], tool.Gesture);
        Assert.Equal([node], inspector.SelectedNodes);
        viewer = (SceneViewerService)typeof(SceneViewport)
            .GetField("service", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewport)!;

        // So do a deactivated tool, a removed tool and a replaced scene.
        foreach (var end in new Action[]
                 {
                     () => tool.IsActive = false,
                     () => registration.Dispose(),
                     () => SetSceneRoot(new Node()),
                 })
        {
            tool.Pointers.Clear();
            Press(new Vector2(100, 100));
            end();
            Move(new Vector2(200, 200));
            Release();
            Assert.Equal([ViewportToolPhase.Pressed, ViewportToolPhase.Cancelled], tool.Gesture);
            Assert.Equal([node], inspector.SelectedNodes);
            registration.Dispose();
            tool.IsActive = true;
            registration = catalog.Add(tool);
            SetSceneRoot(root);
        }

        // A declined press picks as usual, here clearing the selection; an inactive tool hears nothing.
        tool.Captures = false;
        Click(new Vector2(100, 100));
        Assert.Empty(inspector.SelectedNodes);
        inspector.Select(node);
        tool.IsActive = false;
        tool.Pointers.Clear();
        var updates = tool.Updates;
        Click(new Vector2(100, 100));
        Assert.Empty(tool.Pointers);
        Assert.True(tool.Updates > updates, "An inactive tool still gets its frame.");
        Assert.Empty(inspector.SelectedNodes);

        // A throwing tool does not break the frame, mid-drag or otherwise.
        tool.IsActive = true;
        tool.Captures = true;
        inspector.Select(node);
        Press(new Vector2(100, 100));
        tool.Throws = true;
        tool.Pointers.Clear();
        Move(new Vector2(200, 200));
        Move(new Vector2(210, 200));
        Release();
        Assert.Equal([ViewportToolPhase.Dragged], tool.Gesture);
        Assert.Equal([node], inspector.SelectedNodes);
        Click(new Vector2(100, 100));
        Assert.Empty(inspector.SelectedNodes);
        Assert.Null(typeof(SceneViewport).GetField("failure", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(viewport));

        void SetSceneRoot(Node value) => typeof(SceneTreeController)
            .GetField("sceneRoot", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(tree, value);

        void Press(Vector2 at)
        {
            input.MousePosition.Returns(at);
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            Frame();
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        }

        void Move(Vector2 to)
        {
            input.MousePosition.Returns(to);
            Frame();
        }

        void Release()
        {
            input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
            Frame();
        }

        void Click(Vector2 at)
        {
            Press(at);
            Release();
        }

        void Frame() => InspectorFormsRenderingTests.Frame(gui, surface, font, current =>
        {
            using (current.Node(960, 540, "viewport").Enter())
            {
                viewport.Render(current);
            }
        });
    }

    sealed class RecordingTool : IViewportTool
    {
        public bool IsActive { get; set; } = true;
        public bool Captures { get; set; } = true;
        public bool Throws { get; set; }
        public int Updates { get; private set; }
        public void Update()
        {
            Updates++;
            if (Throws)
            {
                throw new InvalidOperationException("tool");
            }
        }

        public List<ViewportToolPointer> Pointers { get; } = [];

        public IEnumerable<ViewportToolPhase> Gesture =>
            Pointers.Select(static p => p.Phase).Where(static phase => phase != ViewportToolPhase.Hover);

        public bool OnPointer(ViewportToolPointer pointer)
        {
            Pointers.Add(pointer);
            return Throws ? throw new InvalidOperationException("tool") : Captures;
        }

        public void Draw(Gizmos gizmos)
        {
            if (Throws)
            {
                throw new InvalidOperationException("tool");
            }

            gizmos.DrawLine(Vector3.Zero, Vector3.UnitY);
        }
    }
}

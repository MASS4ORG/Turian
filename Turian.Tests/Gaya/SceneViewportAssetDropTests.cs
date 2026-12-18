namespace Turian.Tests;

/// <summary>
/// Drags model assets from the Asset Browser into the actual two-pass scene viewport and checks the surface preview,
/// the placement, its undo step and the cases that must change nothing.
/// </summary>
[Collection(SerialTests.Name)]
public sealed partial class SceneViewportAssetDropTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    static readonly Vector2 aimAtFloor = new(480f, 270f);
    static readonly Vector2 aimAtGround = new(480f, 500f);
    static readonly Vector2 outside = new(-1f);

    /// <summary>The preview is drawn on the surface while nothing in the scene, selection or undo history changes.</summary>
    [Fact]
    public void HoverShowsAPreviewWithoutTouchingTheScene()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.Frame();
        var without = h.Pixels();

        h.BeginDrag(h.BoxEntry);
        h.Move(aimAtFloor);

        Assert.NotNull(h.Viewer.PreviewRoot);
        Assert.Equal(h.BoxName, Assert.Single(h.Viewer.PreviewRoot.Children).Name);
        Assert.NotEqual(without, h.Pixels());
        Assert.Empty(h.Floor.Children);
        Assert.Equal(["Floor", "Light"], h.Root.Children.Select(static child => child.Name));
        Assert.False(h.Undo.CanUndo);
        Assert.False(h.Scene.IsModified);
        Assert.Null(h.Inspector.SelectedNode);
    }

    /// <summary>The drop creates one model node under the node that was hit, standing on the tilted surface.</summary>
    [Fact]
    public void DropCreatesAModelNodeUnderTheHitNodeStandingOnTheSurface()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.DragOnto(h.BoxEntry, aimAtFloor);

        var node = Assert.Single(h.Floor.Children);
        Assert.Equal(h.BoxName, node.Name);
        Assert.Equal(2, h.Root.Children.Count);
        Assert.Equal(h.BoxId, node.GetComponent<ModelComponent>()!.Model!.AssetId);
        AssertNear(h.FloorNormal, node.GlobalTransform.Up);
        AssertNear(Vector3.One, node.GlobalTransform.Scale);
        var floorPoint = h.PlaneHit(aimAtFloor, h.Floor.Position, h.FloorNormal);
        AssertNear(floorPoint, Harness.BaseOf(node));
        Assert.Same(node, h.Inspector.SelectedNode);
        Assert.Null(h.Viewer.PreviewRoot);
        Assert.True(h.Scene.IsModified);
        Assert.Equal("Place Model", h.Undo.UndoLabel);
    }

    /// <summary>One undo removes the whole placement, and redo brings back the same node in the same place.</summary>
    [Fact]
    public void UndoRemovesThePlacementAndRedoRestoresIt()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.DragOnto(h.BoxEntry, aimAtFloor);
        var placed = h.Floor.Children.Single();
        var transform = placed.Transform;

        h.Undo.Undo();

        Assert.Empty(h.Floor.Children);
        Assert.Equal(2, h.Root.Children.Count);
        Assert.False(h.Undo.CanUndo);
        Assert.True(h.Undo.CanRedo);

        h.Undo.Redo();
        h.Frame();

        var restored = Assert.Single(h.Floor.Children);
        Assert.Same(h.Floor, restored.Parent);
        Assert.Equal(h.BoxName, restored.Name);
        Assert.Equal(h.BoxId, restored.GetComponent<ModelComponent>()!.Model!.AssetId);
        AssertNear(transform.Position, restored.Transform.Position);
        AssertNear(transform.Scale, restored.Transform.Scale);
        AssertNear(transform.Up, restored.Transform.Up);
        Assert.False(h.Undo.CanRedo);
    }

    /// <summary>Off any geometry the model stands upright on the ground plane, directly under the scene root.</summary>
    [Fact]
    public void DropOffGeometryStandsOnTheGroundUnderTheRoot()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.DragOnto(h.BoxEntry, aimAtGround);

        var node = Assert.Single(h.Root.Children, child => child.Name == h.BoxName);
        Assert.Same(h.Root, node.Parent);
        Assert.Empty(h.Floor.Children);
        AssertNear(Vector3.UnitY, node.GlobalTransform.Up);
        AssertNear(h.PlaneHit(aimAtGround, Vector3.Zero, Vector3.UnitY), Harness.BaseOf(node));
        Assert.Same(node, h.Inspector.SelectedNode);
    }

    /// <summary>Escape cancels the drag: the preview disappears and releasing the button places nothing.</summary>
    [Fact]
    public void EscapeCancelsThePreviewAndThePlacement()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.BeginDrag(h.BoxEntry);
        h.Move(aimAtFloor);
        Assert.NotNull(h.Viewer.PreviewRoot);

        h.Input.IsKeyPressed(GKey.Escape).Returns(true);
        h.Frame();
        h.Input.IsKeyPressed(GKey.Escape).Returns(false);
        h.Frame();
        h.Release();

        Assert.Null(h.Viewer.PreviewRoot);
        AssertUntouched(h);
    }

    /// <summary>Leaving the viewport removes the preview, releasing outside places nothing and re-entering previews again.</summary>
    [Fact]
    public void LeavingTheViewportRemovesThePreview()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.BeginDrag(h.BoxEntry);
        h.Move(aimAtFloor);
        Assert.NotNull(h.Viewer.PreviewRoot);

        h.Move(outside);
        Assert.Null(h.Viewer.PreviewRoot);
        h.Move(aimAtFloor);
        Assert.NotNull(h.Viewer.PreviewRoot);
        h.Move(outside);
        h.Release();
        h.Frame();

        Assert.Null(h.Viewer.PreviewRoot);
        AssertUntouched(h);
    }

    /// <summary>Entries that are not models are refused, and a payload of another type is ignored altogether.</summary>
    [Fact]
    public void NonModelsAndForeignPayloadsAreNotAccepted()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        Assert.True(h.CanAccept(Harness.Payload(h.BoxEntry)));
        Assert.False(h.CanAccept(Harness.Payload(h.TextureEntry)));
        Assert.False(h.CanAccept(Harness.Payload()));

        h.BeginDrag(h.TextureEntry);
        h.Move(aimAtFloor);
        Assert.Null(h.Viewer.PreviewRoot);
        h.Release();
        h.Frame();
        AssertUntouched(h);

        h.BeginDrag("not an asset");
        h.Move(aimAtFloor);
        Assert.Null(h.Viewer.PreviewRoot);
        h.Release();
        h.Frame();
        AssertUntouched(h);
    }

    /// <summary>A running play session accepts no drop and shows no preview.</summary>
    [Fact]
    public void PlayModeAcceptsNothing()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        typeof(PlayModeService).GetProperty(nameof(PlayModeService.State))!.SetValue(h.Play, PlayState.Playing);
        Assert.False(h.CanAccept(Harness.Payload(h.BoxEntry)));

        h.BeginDrag(h.BoxEntry);
        h.Move(aimAtFloor);
        Assert.Null(h.Viewer.PreviewRoot);
        h.Release();
        h.Frame();

        AssertUntouched(h);
    }

    /// <summary>The Scene Tree lists the placed node, even though it was open before the drop.</summary>
    [Fact]
    public void SceneTreeShowsThePlacedNode()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var rows = h.OpenSceneTree();
        Assert.DoesNotContain(rows(), row => row.Label == h.BoxName);

        h.DragOnto(h.BoxEntry, aimAtFloor);
        h.SceneTreeFrame();

        var placed = h.Floor.Children.Single();
        Assert.Contains(rows(), row => ReferenceEquals(row.Tag, placed));
    }

    static void AssertUntouched(Harness h)
    {
        Assert.Empty(h.Floor.Children);
        Assert.Equal(["Floor", "Light"], h.Root.Children.Select(static child => child.Name));
        Assert.False(h.Undo.CanUndo);
        Assert.False(h.Scene.IsModified);
        Assert.Null(h.Inspector.SelectedNode);
        Assert.False(h.Gui.IsDragging);
    }

    static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"expected {expected} but was {actual}");

    /// <summary>A scene with a tilted, scaled floor in front of the editor camera and a drag source for a small box.</summary>
    internal sealed class Harness : IDisposable
    {
        // Half of the box's side: its origin is at its centre, so the base lies this far below it.
        const float boxHalf = 0.25f;

        readonly string folder = Directory.CreateTempSubdirectory("turian-asset-drop-").FullName;
        readonly AssetManager assets = new();
        readonly SettingsService settings = new();
        readonly SceneTreeController tree;
        readonly BuildManager build = new(new AppSettings(), NullLogger.Instance);
        readonly ServiceProvider playServices = new ServiceCollection().BuildServiceProvider();
        readonly SceneViewport viewport;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(960, 540));
        readonly Font font = Font.FromFamilyName("sans-serif", 14);
        readonly ServiceProvider services;
        readonly ModelImportAsset boxAsset;
        readonly ModelImportAsset statueAsset;
        readonly ModelImportAsset floorAsset;
        readonly ModelImportAsset splitAsset;
        SceneTreePanel? panel;
        Gui? panelGui;

        internal Harness(VulkanFixture fixture)
        {
            ProjectPackages.OptOutOfDefault(folder, ProjectPackages.RenderBrick);
            var directory = Directory.CreateDirectory(Path.Combine(folder, "Assets")).FullName;
            floorAsset = Import(directory, "floor.glb", FloorGeometry());
            boxAsset = Import(directory, "Box.glb", BoxGeometry());
            splitAsset = Import(directory, "Split.glb", FloorGeometry(), splitAt: 3);
            statueAsset = Import(directory, "Statue.glb", StatueGeometry(), StatueSceneGraph);
            Database = new AssetDatabase();
            using (var importer = new AssetImporter(NullLogger.Instance, Database, settings))
            {
                importer.GenerateMetaFiles(directory);
            }

            BoxEntry = new AssetEntry(Path.Combine(directory, "Box.glb"), false, boxAsset, directory);
            StatueEntry = new AssetEntry(Path.Combine(directory, "Statue.glb"), false, statueAsset, directory);
            TextureEntry = new AssetEntry(Path.Combine(directory, "picture.png"), false,
                new TextureAsset { Id = Guid.NewGuid() }, directory);

            services = new ServiceCollection().AddSingleton(Database).AddSingleton<IRenderDevice>(fixture.Vulkan)
                .BuildServiceProvider();
            Root = new Node { Name = "Root" };
            Floor = new Node
            {
                Name = "Floor",
                Position = new Vector3(0f, 1f, 3f),
                Orientation = FloorOrientation,
                Scale = new Vector3(2f),
                Parent = Root,
            };
            Floor.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(floorAsset.Id) });
            var light = new Node { Name = "Light", Position = new Vector3(0f, 4f, -2f), Parent = Root };
            light.AddComponent(LightComponent.CreatePointLight(40f, Vector4.One));
            Root.Awake(null, services);

            Scene = new Prefab { Id = Guid.NewGuid(), RelativePath = "Assets/scene.prefab" };
            var loader = Substitute.For<IAssetLoader>();
            tree = new SceneTreeController(assets, settings, null!, loader, Substitute.For<ISceneManager>(), Database);
            Inspector = new NodeInspectorController(assets);
            Undo = new UndoService(tree, Inspector, assets, loader);
            assets.OpenAsset(Scene);
            tree.OpenAsset(Scene);
            typeof(SceneTreeController).GetField("sceneRoot", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(tree, Root);
            Play = new PlayModeService(Substitute.For<IPlaySceneHost>(), Database, playServices, NullLogger.Instance);
            // Grid snapping would round every pointer position; the tests of it switch it on themselves.
            View.Tools.SnapEnabled = false;
            viewport = new SceneViewport(fixture.Vulkan, Database, tree, Inspector, new GizmoDrawerCatalog(build), Play,
                View, NullLogger.Instance, Undo, types: Types);

            Input.MousePosition.Returns(outside);
            Gui = new Gui { Input = Input };
            Frame();
            Viewer = (SceneViewerService)typeof(SceneViewport)
                .GetField("service", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewport)!;
        }

        internal static Quaternion FloorOrientation { get; } =
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, -30f * MathF.PI / 180f);

        internal IInputHandler Input { get; } = Substitute.For<IInputHandler>();
        internal EditorCameraSettings View { get; } = new();
        internal AssetTypeCatalog Types { get; } = new();
        internal SceneViewport Viewport => viewport;
        internal Gui Gui { get; }
        internal AssetDatabase Database { get; }
        internal Prefab Scene { get; }
        internal Node Root { get; }
        internal Node Floor { get; }
        internal NodeInspectorController Inspector { get; }
        internal UndoService Undo { get; }
        internal PlayModeService Play { get; }
        internal SceneViewerService Viewer { get; }
        internal AssetEntry BoxEntry { get; }
        internal AssetEntry StatueEntry { get; }
        internal AssetEntry TextureEntry { get; }
        internal Guid BoxId => boxAsset.Id;

        /// <summary>The floor's quad as a model of two submeshes: one triangle each.</summary>
        internal Guid SplitId => splitAsset.Id;

        internal string BoxName => "Box";
        internal Vector3 FloorNormal => Vector3.Transform(Vector3.UnitY, FloorOrientation);

        /// <summary>The world point where a box dropped at its node's origin would have its base.</summary>
        internal static Vector3 BaseOf(Node node) => node.GlobalTransform.Position - (node.GlobalTransform.Up * boxHalf);

        internal SceneTreePanel TreePanel => panel!;
        internal SceneTreeController Tree => tree;

        /// <summary>Saves a node as a prefab file in the project and returns its browser entry.</summary>
        internal AssetEntry AddPrefab(string name, Node content)
        {
            var directory = Path.Combine(folder, "Assets");
            var path = Path.Combine(directory, name + ".prefab");
            File.WriteAllText(path, PrefabAuthoring.Serialize(content, id => PrefabInstances.ReadPrefabJson(Database, id)));
            using (var importer = new AssetImporter(NullLogger.Instance, Database, settings))
            {
                importer.GenerateMetaFiles(directory);
            }

            return new AssetEntry(path, false, Asset.Load(path + ".meta"), directory);
        }

        internal static ReferenceDragPayload Payload(params AssetEntry[] entries) =>
            new(Guid.Empty, "drag") { Entries = entries };

        /// <summary>Renders one frame of the viewport and flushes the undo history, like the Studio loop.</summary>
        internal void Frame()
        {
            InspectorFormsRenderingTests.Frame(Gui, surface, font, current =>
            {
                using (current.Node(960, 540, "viewport").Enter())
                {
                    viewport.Render(current);
                }
            });
            Undo.Flush();
        }

        /// <summary>Starts a pointer drag from a stand-in browser tile with the button held.</summary>
        internal void BeginDrag(object payload)
        {
            Input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            Input.MousePosition.Returns(outside);
            Frame();
            Assert.True(Gui.BeginDrag<object>("assets/tile", payload));
            Frame();
            Assert.True(Gui.IsDragging);
        }

        /// <summary>Starts a drag of a browser entry, as the Asset Browser does.</summary>
        internal void BeginDrag(AssetEntry entry) => BeginDrag(Payload(entry));

        /// <summary>Moves the held pointer to a pixel and renders the resulting frame.</summary>
        internal void Move(Vector2 pixel)
        {
            Input.MousePosition.Returns(pixel);
            Frame();
        }

        /// <summary>Releases the button, which drops the drag where it is, then renders the frame after the drop.</summary>
        internal void Release()
        {
            Input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
            Frame();
            Frame();
        }

        /// <summary>Drags an entry over a pixel and drops it there.</summary>
        internal void DragOnto(AssetEntry entry, Vector2 pixel)
        {
            BeginDrag(entry);
            Move(pixel);
            Release();
        }

        /// <summary>A copy of the latest rendered picture of the viewport.</summary>
        internal byte[] Pixels() => [.. (byte[])typeof(SceneViewport)
            .GetField("pixels", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewport)!];

        /// <summary>Whether the viewport would accept a payload, which is what outlines the view in red or green.</summary>
        internal bool CanAccept(ReferenceDragPayload payload) => (bool)typeof(SceneViewport)
            .GetMethod("CanAcceptAssetDrop", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewport, [payload])!;

        /// <summary>The world point under a pixel on a plane.</summary>
        internal Vector3 PlaneHit(Vector2 pixel, Vector3 point, Vector3 normal)
        {
            var ray = CameraMath.ScreenPointToRay(Viewer.Camera, pixel, new Vector2(Viewer.Width, Viewer.Height))!.Value;
            return ray.GetPoint(Vector3.Dot(point - ray.Origin, normal) / Vector3.Dot(ray.Direction, normal));
        }

        /// <summary>Opens a Scene Tree on the same services and returns its current rows.</summary>
        internal Func<List<TreeItem>> OpenSceneTree()
        {
            panelGui = new Gui { Input = Substitute.For<IInputHandler>() };
            panelGui.Input.MousePosition.Returns(outside);
            panel = new SceneTreePanel(tree, Inspector, assets, null!, null!, settings, Undo, null!, null!, null!,
                Database, View, types: Types);
            ((TreeViewState)typeof(SceneTreePanel).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(panel)!).DefaultExpandedDepth = 3;
            SceneTreeFrame();
            return () => (List<TreeItem>)typeof(SceneTreePanel)
                .GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
        }

        internal void SceneTreeFrame() =>
            InspectorFormsRenderingTests.Frame(panelGui!, surface, font, panel!.Render);

        public void Dispose()
        {
            viewport.Dispose();
            Undo.Dispose();
            build.Dispose();
            playServices.Dispose();
            services.Dispose();
            surface.Dispose();
            ModelAsset.InvalidateCacheEntry(boxAsset.Id);
            ModelAsset.InvalidateCacheEntry(statueAsset.Id);
            ModelAsset.InvalidateCacheEntry(floorAsset.Id);
            ModelAsset.InvalidateCacheEntry(splitAsset.Id);
            Directory.Delete(folder, recursive: true);
        }

        static ModelImportAsset Import(string directory, string file, (Vertex[] Vertices, uint[] Indices) geometry,
            string? sceneGraph = null, int splitAt = 0)
        {
            var path = Path.Combine(directory, file);
            GltfGeometryFixture.Save(path, geometry.Vertices, geometry.Indices, sceneGraph, splitAt);
            var asset = (ModelImportAsset)new GltfModelImporter().CreateAsset(path);
            Serializer.Save(path + ".meta", asset);
            return asset;
        }

        // A 2x2 quad in the XZ plane facing up, drawn green.
        static (Vertex[], uint[]) FloorGeometry()
        {
            var green = new Vector3(0.2f, 0.7f, 0.3f);
            Vertex Corner(float x, float z) => new(new Vector3(x, 0f, z), green) { Normal = Vector3.UnitY };
            return ([Corner(-1f, -1f), Corner(1f, -1f), Corner(1f, 1f), Corner(-1f, 1f)], [0, 1, 2, 0, 2, 3]);
        }

        // A cube centred on its origin, drawn orange.
        static (Vertex[], uint[]) BoxGeometry()
        {
            var orange = new Vector3(0.9f, 0.4f, 0.1f);
            Vertex[] vertices =
            [
                .. from z in new[] { -boxHalf, boxHalf }
                from y in new[] { -boxHalf, boxHalf }
                from x in new[] { -boxHalf, boxHalf }
                let position = new Vector3(x, y, z)
                select new Vertex(position, orange) { Normal = Vector3.Normalize(position) },
            ];
            uint[] indices =
            [
                0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 4, 6, 0, 6, 2,
                1, 3, 7, 1, 7, 5, 2, 6, 7, 2, 7, 3, 0, 1, 5, 0, 5, 4,
            ];
            return (vertices, indices);
        }
    }
}

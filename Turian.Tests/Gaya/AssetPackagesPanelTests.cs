namespace Turian.Tests;

/// <summary>Drives the Asset Packages window over a small imported project: rows, drag and drop, edits and undo.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetPackagesPanelTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-packages-panel-").FullName;
    readonly SettingsService settings = new();
    readonly AssetDatabase database = new();
    readonly AssetImporter importer;
    readonly BuildManager build;
    readonly UndoService undo;
    readonly AssetAutoSave autoSave;
    readonly BuildDeliverySession deliveries;
    readonly AssetWorkspace documents;
    readonly AssetRevealService reveal = new();
    readonly BackgroundTaskManager tasks = new();
    readonly AssetPackagesPanel panel;
    readonly List<string> shown = [];
    readonly Guid profile;
    readonly Guid scene = Guid.NewGuid();
    readonly Guid menu = Guid.NewGuid();
    readonly Guid texture = Guid.NewGuid();
    readonly Guid unused = Guid.NewGuid();
    readonly Guid script = Guid.NewGuid();
    readonly Gui gui;
    readonly IInputHandler input = Substitute.For<IInputHandler>();
    readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1100, 700));
    readonly Font font = Font.FromFamilyName("sans-serif", 14);

    /// <summary>A project with a scene a script loads, a texture it uses, a menu prefab and an unused texture.</summary>
    public AssetPackagesPanelTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "Assets"));
        var project = new AppSettings { Title = "game", ProjectAbsoluteDir = root };
        settings.Set(project);
        ProjectSettingsFiles.CreateProjectAsset(project, [], []);
        ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);
        ProjectSettingsFiles.CreateBuildProfile(project, new BuildProfile { Name = "Player" });
        profile = Assert.Single(BuildProfiles.List(project)).Id;
        build = new BuildManager(project, NullLogger.Instance);
        importer = new AssetImporter(NullLogger.Instance, database, settings, build);
        importer.StopMonitoring();

        // Written after the importer started, so the catalog holds only these records.
        WriteCatalog(
            Record("Assets/Scenes/level.prefab", scene, $$"""{"MaterialId": "{{texture}}"}"""),
            Record("Assets/Art/stone.png", texture, "stone"),
            Record("Assets/UI/menu.prefab", menu, "menu"),
            Record("Assets/Art/old.png", unused, "old"),
            Record("Assets/Code/Loader.cs", script, $"// {scene}"));

        var loader = Substitute.For<IAssetLoader>();
        var assets = new AssetManager();
        var selection = new NodeInspectorController(assets);
        var tree = new SceneTreeController(assets, settings, importer, loader, Substitute.For<ISceneManager>(),
            database);
        undo = new UndoService(tree, selection, assets, loader);
        var inspections = new AssetInspectionService(importer, new AssetTypeCatalog(), settings, loader,
            NullLogger.Instance);
        autoSave = new AssetAutoSave(inspections, TimeSpan.FromHours(1));
        documents = new AssetWorkspace(assets, settings, [new FakeDocumentKind()]);
        deliveries = new BuildDeliverySession(settings, inspections, autoSave, undo);
        panel = new AssetPackagesPanel(settings, deliveries, build,
            new BackgroundTaskRunner(tasks, NullLogger.Instance), new UnsavedWork(documents, autoSave), reveal,
            shown.Add, NullLogger.Instance);
        input.MousePosition.Returns(new Vector2(-1));
        input.GetTypedCharacters().Returns(string.Empty);
        gui = new Gui { Input = input };
        Settle();
    }

    /// <summary>With no package authored there is one, named like the project, and unused assets are set apart.</summary>
    [Fact]
    public void RowsGroupWhatShipsByWhy()
    {
        var rows = Model().Rows();

        Assert.Equal(
            ["game.oap", "level.prefab", "Pulled in automatically", "stone.png", "Unused", "menu.prefab", "old.png"],
            Order(rows));
        var package = rows[0];
        Assert.Equal(2, package.Count);
        Assert.Equal(AssetPackageWhy.Script, rows.Single(r => r.File == scene).Why);
        Assert.Equal(AssetPackageWhy.Dependency, rows.Single(r => r.File == texture).Why);
        Assert.Equal(scene, rows.Single(r => r.File == texture).NeededBy);
        Assert.All(rows.Where(r => r.File == menu || r.File == unused),
            static r => Assert.Equal(AssetPackageRowKind.Unused, r.Section));
        Assert.Equal([script, scene, texture], Model().Chain(texture));
        Assert.Equal(["game.oap", "Pulled in automatically", "stone.png"], Order(Model().Rows("stone")));
    }

    /// <summary>Rules and assignments are listed before what comes along, and parts fold into their source file.</summary>
    [Fact]
    public void RowsListAssignmentsAndRulesFirst()
    {
        var part = Guid.NewGuid();
        var inventory = new BuildManifest
        {
            Assets =
            [
                Asset(scene, "Assets/a.glb", 10, [part]), Asset(part, "Assets/a.glb", 5, [], scene),
                Asset(menu, "Assets/UI/menu.prefab", 7, []),
            ],
        };
        var delivery = new BuildDelivery();
        delivery.AddPackage("menus", "game");
        delivery.Packages[1].Folders.Add("Assets/UI");
        delivery.Assign([scene], "menus");

        var model = AssetPackageModel.Build(inventory, delivery, "game", null,
            new Dictionary<Guid, long> { [scene] = 3, [part] = 1 });
        var rows = model.Rows();

        Assert.Equal(["game.oap", "menus.oap", "a.glb", "Assets/UI", "menu.prefab"], Order(rows));
        Assert.Equal(4, rows.Single(r => r.File == scene).Bytes);
        Assert.False(rows.Single(r => r.File == scene).Estimated);
        Assert.True(rows.Single(r => r.File == menu).Estimated);
        Assert.Equal("menus", model.AssignedTo(scene));
        Assert.Empty(model.Problems);
    }

    /// <summary>A new package gets the next free name and is renamed where it appears; F2 renames again.</summary>
    [Fact]
    public void NewPackageStartsAnInlineRename()
    {
        Click("assetPackages/new");

        Assert.Equal(["game", "package-1"], Delivery().Packages.Select(static p => p.Id));
        Assert.Equal("package/package-1", Tree().EditingId);
        Tree().EditingText = "menus";
        Press(GKey.Enter);
        Frame();

        Assert.Equal(["game", "menus"], Delivery().Packages.Select(static p => p.Id));
        Assert.True(panel.CanRename);
        panel.RenameSelected();
        Assert.Equal("package/menus", Tree().EditingId);
        Tree().EditingText = "game";
        Frame();
        Press(GKey.Enter);
        Frame();
        Assert.Equal(["game", "menus"], Delivery().Packages.Select(static p => p.Id));
    }

    /// <summary>A row dragged onto another package is assigned to it, and Delete makes it automatic again.</summary>
    [Fact]
    public void DraggingARowAssignsItAndDeleteUndoesTheAssignment()
    {
        Assert.True(deliveries.Edit(profile, "New Package", static d => d.AddPackage("menus", "game")));
        Settle();

        Drag(RowNode("stone.png"), RowNode("menus.oap"));

        Assert.Equal([texture], Delivery().Packages.Single(static p => p.Id == "menus").Roots);
        Tree().SelectedId = Model().Rows().Single(r => r.File == texture && r.Package == "menus").Key;
        Frame();
        Assert.True(panel.CanDelete);
        panel.DeleteSelected();
        Assert.Empty(Delivery().Packages.Single(static p => p.Id == "menus").Roots);

        undo.Undo();
        Settle();
        Assert.Equal([texture], Delivery().Packages.Single(static p => p.Id == "menus").Roots);
        Assert.Equal("menus", Model().AssignedTo(texture));
    }

    /// <summary>Files and folders dragged from the Assets panel become assignments and folder rules.</summary>
    [Fact]
    public void AssetsPanelDropAssignsFilesAndFolders()
    {
        var folder = new AssetEntry(Path.Combine(root, "Assets", "UI"), true, null, null);
        var file = new AssetEntry(Path.Combine(root, "Assets", "Art", "old.png"), false,
            new Asset { Id = unused, RelativePath = "Assets/Art/old.png" }, null);
        var code = new AssetEntry(Path.Combine(root, "Assets", "Code", "Loader.cs"), false,
            new Asset { Id = script, RelativePath = "Assets/Code/Loader.cs" }, null);

        Drop("game.oap", new ReferenceDragPayload(Guid.Empty, "UI", folder.AbsolutePath, true)
        {
            Entries = [folder, file, code],
        });

        var package = Assert.Single(Delivery().Packages);
        Assert.Equal([unused], package.Roots);
        Assert.Equal(["Assets/UI"], package.Folders);
        Assert.Contains("Loader.cs", Field<string>("notice"));
    }

    /// <summary>Leaving out something the build needs is explained by path and fixed by one button.</summary>
    [Fact]
    public void BannerIncludesANeededAssetAgain()
    {
        Assert.True(deliveries.Edit(profile, "Leave Out", d => d.LeaveOut([texture])));
        Settle();

        var problem = Assert.Single(Model().Problems);
        Assert.Equal(AssetPackageProblemKind.LeftOutButNeeded, problem.Kind);
        Assert.Equal([texture], problem.Ids);
        Assert.Equal([scene], problem.Users);
        Assert.Equal(AssetPackageWhy.Needed, Model().Rows().Single(r => r.File == texture).Why);
        Click("assetPackages/problem0/fix");

        Assert.Empty(Delivery().Exclude);
        Assert.Empty(Model().Problems);
    }

    /// <summary>The unused group's choice leaves unused assets out, and they are then listed as left out.</summary>
    [Fact]
    public void UnusedAssetsCanBeLeftOut()
    {
        Tree().SelectedId = AssetPackageModel.UnusedKey;
        Settle();

        Click("assetPackages/unused/leave");

        Assert.False(Delivery().LegacyShipUntracked);
        Assert.Empty(Model().Unused);
        Assert.All(Model().Rows().Where(r => r.File == menu || r.File == unused),
            static r => Assert.Equal(AssetPackageRowKind.LeftOut, r.Section));
    }

    /// <summary>Typed labels and size budgets are applied to the selected package, creating the implicit one.</summary>
    [Fact]
    public void PackageDetailsSetLabelsAndBudget()
    {
        Tree().SelectedId = AssetPackageModel.PackageKey("game");
        Settle();

        EnterText("assetPackages/package/labels", "ui, hud");
        Click("assetPackages/package/labels/apply");
        EnterText("assetPackages/package/budget", "2");
        Click("assetPackages/package/budget/apply");

        Assert.Equal(["ui", "hud"], Assert.Single(Delivery().Packages).Labels);
        Assert.Equal(2 * 1024 * 1024, Delivery().Budgets.Packages["game"]);
    }

    /// <summary>A package's right-click menu deletes it, and its files are placed automatically again.</summary>
    [Fact]
    public void ContextMenuDeletesAPackage()
    {
        Assert.True(deliveries.Edit(profile, "New Package", d =>
        {
            d.AddPackage("menus", "game");
            d.Assign([texture], "menus");
        }));
        Settle();

        input.MousePosition.Returns(RowNode("menus.oap").Rect.Center);
        Frame();
        input.IsMouseButtonPressed(GMouseButton.Right).Returns(true);
        Frame();
        input.IsMouseButtonPressed(GMouseButton.Right).Returns(false);
        Frame();
        Frame();
        Click("/menubar/assetPackages/menu/v0/i2");

        Assert.Equal(["game"], Delivery().Packages.Select(static p => p.Id));
        Assert.Null(Model().AssignedTo(texture));
    }

    BuildDelivery Delivery() => deliveries.Read(profile)!;

    T Field<T>(string name) => (T)typeof(AssetPackagesPanel)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;

    AssetPackageModel Model() => Field<AssetPackageModel>("model");

    TreeViewState Tree() => Field<TreeViewState>("state");

    static string[] Order(IReadOnlyList<AssetPackageRow> rows) => [.. rows.Select(static r => r.Kind switch
    {
        AssetPackageRowKind.Pulled => "Pulled in automatically",
        AssetPackageRowKind.Unused => "Unused",
        _ => r.Name,
    })];

    static BuildManifestAsset Asset(Guid id, string path, long bytes, List<Guid> uses, Guid source = default) => new()
    {
        Id = id,
        SourceGuid = source == default ? id : source,
        ProjectRelativePath = path,
        RawBytes = bytes,
        Packages = ["candidate"],
        DirectDependencies = uses,
    };

    AssetRecord Record(string path, Guid id, string content)
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return new AssetRecord { AssetId = id, SourceRelativePath = path, ImportedRelativePath = path };
    }

    void WriteCatalog(params AssetRecord[] records)
    {
        Directory.CreateDirectory(Path.Combine(root, ".Cache"));
        Serializer.Save(Path.Combine(root, ".Cache", "assetCatalog.json"),
            new AssetCatalog { Version = AssetCatalog.CurrentVersion, Records = [.. records] });
    }

    void Settle()
    {
        Frame();
        panel.Loading?.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Frame();
        Frame();
    }

    void Frame(Action<Gui>? render = null)
    {
        surface.Canvas.Clear(new SKColor(24, 25, 29));
        InspectorFormsRenderingTests.Frame(gui, surface, font, render ?? panel.Render);
    }

    IEnumerable<LayoutNode> Nodes() => Walk(gui.RootNode!);

    static IEnumerable<LayoutNode> Walk(LayoutNode node) => new[] { node }.Concat(node.Children.SelectMany(Walk));

    // The tree draws its rows in the order of the visible items, so a label finds its row.
    LayoutNode RowNode(string label)
    {
        var visible = (List<TreeItem>)typeof(TreeViewState)
            .GetProperty("VisibleItems", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Tree())!;
        var index = visible.FindIndex(item => item.Label == label);
        if (index < 0)
        {
            foreach (var item in Field<List<TreeItem>>("items").Where(static item => item.HasChildren))
            {
                Tree().SetExpanded(item.Id, true);
            }

            Frame();
            Frame();
            index = visible.FindIndex(item => item.Label == label);
        }

        Assert.True(index >= 0, $"No row '{label}' among {string.Join(", ", visible.Select(static i => i.Label))}.");
        return Nodes().Single(node => node.Id == $"treeview/row{index}");
    }

    void Click(string id)
    {
        var node = Nodes().Single(node => node.Id == id);
        input.MousePosition.Returns(node.Rect.Center);
        Frame();
        Button(down: true, pressed: true);
        Frame();
        Button(down: false, pressed: false);
        Frame();
        Frame();
    }

    void Button(bool down, bool pressed)
    {
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(pressed);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(down);
        input.IsMouseButtonUp(GMouseButton.Left).Returns(!down);
    }

    void Drag(LayoutNode from, LayoutNode to)
    {
        var start = new Vector2(from.Rect.X + 80, from.Rect.Center.Y);
        var end = new Vector2(to.Rect.X + 80, to.Rect.Center.Y);
        input.MousePosition.Returns(start);
        Frame();
        Button(down: true, pressed: true);
        Frame();
        Button(down: true, pressed: false);
        input.MousePosition.Returns((start + end) / 2);
        Frame();
        input.MousePosition.Returns(end);
        Frame();
        Frame();
        Button(down: false, pressed: false);
        Frame();
        Frame();
        input.MousePosition.Returns(new Vector2(-1));
        Frame();
    }

    void Drop(string row, object payload)
    {
        var item = Field<List<TreeItem>>("items").Single(item => item.Label == row);
        typeof(AssetPackagesPanel).GetMethod("OnDrop", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(panel, [item, payload]);
        Frame();
        Frame();
    }

    void Press(GKey key)
    {
        input.IsKeyPressed(key).Returns(true);
        input.IsEnterPressed().Returns(key == GKey.Enter);
        Frame();
        input.IsKeyPressed(key).Returns(false);
        input.IsEnterPressed().Returns(false);
    }

    void EnterText(string id, string value)
    {
        Click(id);
        input.GetTypedCharacters().Returns(value);
        Frame();
        input.GetTypedCharacters().Returns(string.Empty);
        Frame();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        panel.Dispose();
        deliveries.Dispose();
        documents.Dispose();
        undo.Dispose();
        importer.Dispose();
        build.Dispose();
        font.Dispose();
        surface.Dispose();
        Directory.Delete(root, recursive: true);
    }
}

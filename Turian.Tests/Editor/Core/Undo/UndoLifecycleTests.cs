namespace Turian.Tests;

/// <summary>History retains only live project and document changes.</summary>
[Collection(SerialTests.Name)]
public sealed class UndoLifecycleTests
{
    /// <summary>Shared workspace wiring around the production undo service and a contributed document kind.</summary>
    sealed class WorkspaceHarness : IDisposable
    {
        readonly Dictionary<Guid, Node> roots = [];
        readonly IAssetLoader loader = Substitute.For<IAssetLoader>();
        readonly ISceneManager scenes = Substitute.For<ISceneManager>();
        readonly SceneDocumentBinder binder;
        readonly NodeInspectorController inspector;
        readonly DocumentWorkspaceBridge bridge;

        public WorkspaceHarness()
        {
            scenes.LoadNodeAsync(Arg.Any<Guid>()).Returns(call => Task.FromResult(roots[call.Arg<Guid>()]));
            var tree = new SceneTreeController(Project.Assets, Project.Settings, null!, loader, scenes, new AssetDatabase());
            inspector = new NodeInspectorController(Project.Assets);
            Project.Undo = new UndoService(tree, inspector, Project.Assets, loader);
            binder = new SceneDocumentBinder(Project.Assets, tree, inspector);
            binder.Attach();
            bridge = new DocumentWorkspaceBridge(Project.Workspace, Documents);
        }

        public DocumentProject Project { get; } = new();

        public UndoService Undo => Project.Undo!;

        public SceneDocument OpenScene(string name)
        {
            var asset = new TemporaryScene(name) { Id = Guid.NewGuid() };
            roots.Add(asset.Id, new Node { Name = name });
            return new SceneDocument(Project.Workspace.Open(asset));
        }

        public Node Root(SceneDocument scene) => roots[scene.AssetId];

        public void Select(AssetInspection inspection) => inspector.Select(inspection);

        public AssetInspection Inspection(DataAssetAsset metadata, ObjectReferencesTests.Stats stats) =>
            new(metadata, Path.Combine(Project.Root, metadata.RelativePath), stats, "Stats", IsPayload: true);

        public IDocumentService Documents { get; } = new DocumentService();

        /// <inheritdoc />
        public void Dispose()
        {
            binder.Dispose();
            bridge.Dispose();
            Undo.Dispose();
            Project.Dispose();
        }
    }

    /// <summary>Removing a document cannot resurrect its discarded redo steps after a failed change.</summary>
    [Fact]
    public void RemovingAnOwnerFiltersThePendingRedoBackup()
    {
        var history = new UndoHistory();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        static UndoStep Step(string label, Guid owner) => new(label, owner,
            new Dictionary<IdObject, ObjectState>(), new Dictionary<IdObject, ObjectState>());
        history.Push(Step("first", first));
        history.Push(Step("second", second));
        history.Undo();
        history.Undo();
        history.Push(Step("pending", first));

        history.Remove(second);
        history.CancelLatest();

        Assert.Equal(["first"], history.RedoSteps.Select(static step => step.Label));
        history.Push(Step("pending", first));
        history.Clear();
        history.CancelLatest();
        Assert.Empty(history.RedoSteps);
    }

    /// <summary>Closing an intervening owner and saving both end a gesture's current step.</summary>
    [Fact]
    public void RemovedAndSealedStepsAreNotExtended()
    {
        using var harness = new SceneTabsHarness();
        var first = harness.Open("one").AssetId;
        var second = Guid.NewGuid();
        var undo = harness.Undo;
        undo.BeginGesture();
        undo.Perform("first", [], static () => { }, static () => { }, document: first);
        var payload = new ObjectReferencesTests.Stats { Health = 1 };
        var inspection = new AssetInspection(new DataAssetAsset { Id = second }, "other.dataasset", payload,
            "Stats", IsPayload: true);
        undo.RecordInspections([inspection], "second");
        payload.Health = 2;
        undo.Flush();
        Assert.Equal([first, second], undo.History.UndoSteps.Select(static step => step.Document));

        undo.History.Remove(second);
        undo.Perform("third", [], static () => { }, static () => { }, document: first);
        undo.History.Seal(first);
        undo.Perform("fourth", [], static () => { }, static () => { }, document: first);
        undo.EndGesture();

        Assert.Equal(["first", "third", "fourth"], undo.History.UndoSteps.Select(static step => step.Label));
    }

    /// <summary>Loading another project's settings clears project steps and unfinished gestures.</summary>
    [Fact]
    public void LoadingSettingsClearsTheProjectHistory()
    {
        using var project = new DocumentProject();
        var loader = Substitute.For<IAssetLoader>();
        var inspector = new NodeInspectorController(project.Assets);
        var tree = new SceneTreeController(project.Assets, project.Settings, null!, loader,
            Substitute.For<ISceneManager>(), new AssetDatabase());
        using var undo = new UndoService(tree, inspector, project.Assets, loader);
        project.Undo = undo;
        undo.Perform("before", [], static () => { }, static () => { }, document: UndoService.ProjectDocument);
        undo.Undo();
        undo.BeginGesture();
        undo.RecordObject(new Node(), "pending");

        project.Settings.Set(new AppSettings { ProjectAbsoluteDir = Path.Combine(project.Root, "another-project") });

        Assert.False(undo.CanUndo);
        Assert.False(undo.CanRedo);
        undo.Flush();
        undo.Perform("after", [], static () => { }, static () => { }, document: UndoService.ProjectDocument);
        undo.Perform("next", [], static () => { }, static () => { }, document: UndoService.ProjectDocument);
        Assert.Equal(2, undo.History.UndoSteps.Count);
    }

    /// <summary>Scene, contributed and DataAsset edits share one ordered history and reactivate their owner on replay.</summary>
    [Fact]
    public void WorkspaceHistoryInterleavesScenesContributedDocumentsAndDataAssets()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var scene = harness.OpenScene("scene");
        var sceneRoot = harness.Root(scene);
        project.Workspace.Save(scene.Wrapper);
        harness.Undo.RecordObject(sceneRoot, "Rename scene root");
        sceneRoot.Name = "changed scene";
        project.Assets.AlterAsset(scene.Wrapper.Asset!);
        harness.Undo.Flush();
        Assert.True(scene.Wrapper.IsDirty);

        var (uiTab, ui) = project.OpenFake("menu");
        ui.Edit("Edit UI");
        Assert.True(uiTab.IsDirty);
        Assert.True(project.Workspace.Save(uiTab).Succeeded);
        Assert.False(uiTab.IsDirty);

        var dataAsset = new DataAssetAsset { Id = Guid.NewGuid(), RelativePath = "Assets/stats.dataasset" };
        var dataTab = project.Workspace.Open(dataAsset);
        var stats = new ObjectReferencesTests.Stats { Health = 10 };
        var inspection = harness.Inspection(dataAsset, stats);
        harness.Select(inspection);
        harness.Undo.RecordInspections([inspection], "Edit Stats");
        stats.Health = 20;
        project.Assets.AlterAsset(dataAsset);
        harness.Undo.Flush();

        Assert.Equal([scene.AssetId, Guid.Parse(uiTab.Id), dataAsset.Id],
            harness.Undo.History.UndoSteps.Select(static step => step.Document));

        dataTab.History.Undo();
        Assert.Equal(10, stats.Health);
        Assert.Same(dataTab, project.Workspace.Active);
        Assert.True(scene.Wrapper.IsDirty);
        Assert.False(uiTab.IsDirty);

        uiTab.History.Undo();
        Assert.Equal(0, ui.Value);
        Assert.Same(uiTab, project.Workspace.Active);
        Assert.True(uiTab.IsDirty);
        Assert.True(scene.Wrapper.IsDirty);

        scene.Wrapper.History.Undo();
        Assert.Equal("scene", sceneRoot.Name);
        Assert.Same(scene.Wrapper, project.Workspace.Active);
        Assert.False(scene.Wrapper.IsDirty);
        Assert.True(dataTab.Asset!.IsModified);

        Assert.False(scene.Wrapper.IsDirty);

        scene.Wrapper.History.Redo();
        Assert.Equal("changed scene", sceneRoot.Name);
        Assert.True(scene.Wrapper.IsDirty);
        uiTab.History.Redo();
        Assert.Equal(1, ui.Value);
        Assert.False(uiTab.IsDirty);
        Assert.Same(uiTab, project.Workspace.Active);
        dataTab.History.Redo();
        Assert.Equal(20, stats.Health);
        Assert.Same(dataTab, project.Workspace.Active);
    }

    /// <summary>A removed foreign step seals an earlier UI step, so a later edit cannot mutate its redo state.</summary>
    [Fact]
    public void RemovingAnInterveningOwnerPreventsStaleUiCoalescing()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var uiTab = project.OpenFake("menu").Tab;
        var ui = new CoalescedEdit(uiTab.History);
        ui.Edit();
        var firstStep = Assert.IsType<Guid>(uiTab.History.LatestStepId);

        var scene = harness.OpenScene("scene");
        var root = harness.Root(scene);
        harness.Undo.RecordObject(root, "Rename scene root");
        root.Name = "changed";
        project.Assets.AlterAsset(scene.Wrapper.Asset!);
        harness.Undo.Flush();
        Assert.Null(uiTab.History.LatestStepId);

        Assert.True(project.Workspace.Close(scene.Wrapper));
        Assert.Null(uiTab.History.LatestStepId);
        ui.Edit();

        Assert.DoesNotContain(harness.Undo.History.UndoSteps, step => step.Document == scene.AssetId);
        Assert.Equal(["UI edit", "UI edit"], harness.Undo.History.UndoSteps.Select(static step => step.Label));
        Assert.NotEqual(firstStep, uiTab.History.LatestStepId);
        uiTab.History.Undo();
        Assert.Equal(1, ui.Value);
    }

    /// <summary>Reading the coalescing token flushes pending scene edits before accepting another UI edit.</summary>
    [Fact]
    public void PendingSceneEditBreaksUiCoalescing()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var uiTab = project.OpenFake("menu").Tab;
        var ui = new CoalescedEdit(uiTab.History);
        ui.Edit();

        var scene = harness.OpenScene("scene");
        var root = harness.Root(scene);
        harness.Undo.RecordObject(root, "Rename scene root");
        root.Name = "changed";
        project.Assets.AlterAsset(scene.Wrapper.Asset!);

        ui.Edit();

        Assert.Equal([Guid.Parse(uiTab.Id), scene.AssetId, Guid.Parse(uiTab.Id)],
            harness.Undo.History.UndoSteps.Select(static step => step.Document));
        Assert.True(scene.Wrapper.IsDirty);
        uiTab.History.Undo();
        Assert.Equal(1, ui.Value);
        Assert.Equal("changed", root.Name);
    }

    /// <summary>One owner's adjacent gesture steps group, but another owner splits the gesture into ordered steps.</summary>
    [Fact]
    public void GestureGroupsContiguousOwnerStepsAndSplitsAtAnotherOwner()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var uiTab = project.OpenFake("menu").Tab;
        var scene = harness.OpenScene("scene");
        int ui;
        int sceneValue;
        using (uiTab.History.BeginGroup("UI gesture"))
        {
            ui = 1;
            uiTab.History.Record("First UI edit", () => ui = 0, () => ui = 1);
            ui = 2;
            uiTab.History.Record("Second UI edit", () => ui = 1, () => ui = 2);
            sceneValue = 1;
            scene.Wrapper.History.Record("Scene edit", () => sceneValue = 0, () => sceneValue = 1);
            ui = 3;
            uiTab.History.Record("Third UI edit", () => ui = 2, () => ui = 3);
            ui = 4;
            uiTab.History.Record("Fourth UI edit", () => ui = 3, () => ui = 4);
        }

        Assert.Equal([Guid.Parse(uiTab.Id), scene.AssetId, Guid.Parse(uiTab.Id)],
            harness.Undo.History.UndoSteps.Select(static step => step.Document));
        Assert.Equal(["UI gesture", "Scene edit", "UI gesture"],
            harness.Undo.History.UndoSteps.Select(static step => step.Label));

        uiTab.History.Undo();
        Assert.Equal(2, ui);
        scene.Wrapper.History.Undo();
        Assert.Equal(0, sceneValue);
        uiTab.History.Undo();
        Assert.Equal(0, ui);
    }

    /// <summary>Reload removes only that owner's steps; replay must not fall through to another owner's step.</summary>
    [Fact]
    public void ReloadingAnOwnerDuringActivationDoesNotUndoTheNextOwner()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var scene = harness.OpenScene("scene");
        var root = harness.Root(scene);
        harness.Undo.RecordObject(root, "Rename scene root");
        root.Name = "changed";
        project.Assets.AlterAsset(scene.Wrapper.Asset!);
        harness.Undo.Flush();
        var (uiTab, ui) = project.OpenFake("menu");
        ui.Edit("Edit UI");
        project.Workspace.Activate(scene.Wrapper);
        project.Workspace.Activated += active =>
        {
            if (ReferenceEquals(active, uiTab))
            {
                Assert.True(project.Workspace.Reload(uiTab));
            }
        };

        uiTab.History.Undo();

        Assert.Equal(0, ui.Value);
        Assert.Equal("changed", root.Name);
        Assert.Same(uiTab, project.Workspace.Active);
        Assert.Equal([scene.AssetId], harness.Undo.History.UndoSteps.Select(static step => step.Document));
        Assert.Equal(scene.AssetId, harness.Undo.History.UndoSteps[^1].Document);
    }

    /// <summary>Reading a scene from its source again drops its steps and keeps the other documents' steps.</summary>
    [Fact]
    public void ReloadingASceneDropsOnlyItsHistory()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var scene = harness.OpenScene("scene");
        var root = harness.Root(scene);
        harness.Undo.RecordObject(root, "Rename scene root");
        root.Name = "changed";
        project.Assets.AlterAsset(scene.Wrapper.Asset!);
        harness.Undo.Flush();
        var (uiTab, ui) = project.OpenFake("menu");
        ui.Edit("Edit UI");

        Assert.True(project.Workspace.Reload(scene.Wrapper));

        Assert.Equal([Guid.Parse(uiTab.Id)], harness.Undo.History.UndoSteps.Select(static step => step.Document));
    }

    /// <summary>Reopening a closed contributed document starts a fresh history; switching projects clears all owners.</summary>
    [Fact]
    public void CloseReopenAndProjectSwitchKeepHistoryOwnerBound()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var scene = harness.OpenScene("scene");
        var root = harness.Root(scene);
        harness.Undo.RecordObject(root, "Rename scene root");
        root.Name = "changed";
        project.Assets.AlterAsset(scene.Wrapper.Asset!);
        harness.Undo.Flush();

        var (uiTab, ui) = project.OpenFake("menu");
        var source = uiTab.SourcePath!;
        ui.Edit("Edit UI");
        Assert.True(project.Workspace.Close(uiTab));
        var reopened = project.Workspace.Open(source)!;
        var reopenedUi = Assert.IsType<FakeDocument>(reopened.Document);
        Assert.Equal(0, reopenedUi.Value);
        Assert.Equal([scene.AssetId], harness.Undo.History.UndoSteps.Select(static step => step.Document));

        project.Settings.Set(new AppSettings { ProjectAbsoluteDir = Path.Combine(project.Root, "next") });

        Assert.False(harness.Undo.CanUndo);
        Assert.False(harness.Undo.CanRedo);
        Assert.Empty(project.Workspace.Documents);
    }

    /// <summary>Closing an inspected asset removes its history and leaves the other asset undoable.</summary>
    [Fact]
    public void ClosingAnInspectedAssetKeepsOtherOwnerHistory()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var firstAsset = new DataAssetAsset { Id = Guid.NewGuid(), RelativePath = "Assets/first.dataasset" };
        var secondAsset = new DataAssetAsset { Id = Guid.NewGuid(), RelativePath = "Assets/second.dataasset" };
        var first = new ObjectReferencesTests.Stats { Health = 10 };
        var second = new ObjectReferencesTests.Stats { Health = 20 };
        var firstInspection = harness.Inspection(firstAsset, first);
        var secondInspection = harness.Inspection(secondAsset, second);
        project.Assets.OpenAsset(firstAsset);
        project.Assets.OpenAsset(secondAsset);

        harness.Select(firstInspection);
        harness.Undo.RecordInspections([firstInspection], "Edit first");
        first.Health = 11;
        harness.Undo.Flush();
        harness.Select(secondInspection);
        harness.Undo.RecordInspections([secondInspection], "Edit second");
        second.Health = 21;
        harness.Undo.Flush();

        Assert.Equal([firstAsset.Id, secondAsset.Id],
            harness.Undo.History.UndoSteps.Select(static step => step.Document));
        Assert.True(project.Assets.CloseAsset(firstAsset));

        Assert.Equal([secondAsset.Id], harness.Undo.History.UndoSteps.Select(static step => step.Document));
        Assert.True(harness.Undo.CanUndo);
        harness.Undo.Undo();
        Assert.Equal(11, first.Health);
        Assert.Equal(20, second.Health);
    }

    /// <summary>A failed grouped undo compensates prior callbacks and leaves the shared step retryable.</summary>
    [Fact]
    public void FailedGroupedUndoRestoresCompletedCallbacksAndCanBeRetried()
    {
        using var harness = new WorkspaceHarness();
        var tab = harness.Project.OpenFake("menu").Tab;
        int value;
        var failFirstUndo = new StrongBox<bool>(true);
        using (tab.History.BeginGroup("Two edits"))
        {
            value = 1;
            tab.History.Record("First", () =>
            {
                if (failFirstUndo.Value)
                {
                    throw new InvalidOperationException("retry this step");
                }

                value = 0;
            }, () => value = 1);
            value = 2;
            tab.History.Record("Second", () => value = 1, () => value = 2);
        }

        tab.History.Undo();

        Assert.Equal(2, value);
        Assert.True(harness.Undo.CanUndo);
        Assert.False(harness.Undo.CanRedo);

        failFirstUndo.Value = false;
        tab.History.Undo();
        Assert.Equal(0, value);
        Assert.False(harness.Undo.CanUndo);
        Assert.True(harness.Undo.CanRedo);
        tab.History.Redo();
        Assert.Equal(2, value);
    }

    /// <summary>Equivalent DataAsset reloads remap live steps; a different replacement drops stale asset history.</summary>
    [Fact]
    public void DataAssetReplacementRemapsEquivalentStateAndDropsDifferentState()
    {
        using var harness = new WorkspaceHarness();
        var project = harness.Project;
        var metadata = new DataAssetAsset { Id = Guid.NewGuid(), RelativePath = "Assets/stats.dataasset" };
        var tab = project.Workspace.Open(metadata);
        var original = new ObjectReferencesTests.Stats { Health = 10 };
        var originalInspection = harness.Inspection(metadata, original);
        harness.Select(originalInspection);
        harness.Undo.RecordInspections([originalInspection], "Edit Stats");
        original.Health = 20;
        project.Assets.AlterAsset(metadata);
        harness.Undo.Flush();

        var equivalent = new ObjectReferencesTests.Stats { Id = original.Id, Health = 20 };
        harness.Select(harness.Inspection(metadata, equivalent));
        tab.History.Undo();
        Assert.Equal(10, equivalent.Health);
        Assert.Equal(20, original.Health);
        tab.History.Redo();
        Assert.Equal(20, equivalent.Health);

        var replacement = new ObjectReferencesTests.Stats { Id = original.Id, Health = 99 };
        harness.Select(harness.Inspection(metadata, replacement));
        Assert.DoesNotContain(harness.Undo.History.UndoSteps, step => step.Document == metadata.Id);
        Assert.DoesNotContain(harness.Undo.History.RedoSteps, step => step.Document == metadata.Id);
    }

    sealed class CoalescedEdit(IDocumentHistory history)
    {
        sealed class Change(int before, int after)
        {
            public int Before { get; } = before;

            public int After { get; set; } = after;
        }

        Guid? stepId;
        Change? current;

        public int Value { get; private set; }

        public void Edit()
        {
            if (stepId is { } step && history.LatestStepId == step)
            {
                current!.After = ++Value;
                return;
            }

            var change = new Change(Value, Value + 1);
            Value = change.After;
            current = change;
            history.Record("UI edit", () => Value = change.Before, () => Value = change.After);
            stepId = history.LatestStepId;
        }
    }
}

namespace Turian.Editor.Core;

/// <summary>
/// Owns the scene graph state for the scene tree panel: loading, saving,
/// node CRUD, selection memory, and asset dirty-marking.
/// </summary>
public sealed partial class SceneTreeController(
    AssetManager assetManager,
    SettingsService settingsService,
    AssetImporter assetImporter,
    IAssetLoader assetLoader,
    ISceneManager sceneManager,
    AssetDatabase database)
    : IPlaySceneHost
{
    /// <summary>Finds nodes matching a hierarchy search and the ancestors needed to display them.</summary>
    public (HashSet<Node> Included, HashSet<Node> Matches) Search(Node root, string query) =>
        SceneTreeSearch.Find(root, query);

    readonly ISceneManager sceneManager = sceneManager ?? throw new ArgumentNullException(nameof(sceneManager));

    readonly Dictionary<Guid, Node> loadedSceneRoots = [];
    readonly Dictionary<Guid, Guid> selectedNodeIdsByAssetId = [];

    Node? sceneRoot;
    Node? runtimeRoot;

    /// <summary>Gets the currently opened asset, if any.</summary>
    public Asset? CurrentAsset { get; private set; }

    /// <summary>Resolves the data assets that nodes loaded for this scene reference.</summary>
    public IAssetLoader AssetLoader => assetLoader;

    /// <summary>
    /// Gets the scene root the editor panels should display, or <c>null</c> when no scene is open.
    /// While play mode is running this is the <em>running</em> hierarchy, so the Scene Tree and
    /// Inspector show live objects.
    /// </summary>
    public Node? CurrentSceneRoot => runtimeRoot ?? sceneRoot;

    /// <summary>Wall time spent loading the edited scene, when its scene manager supplies timings.</summary>
    public double? CurrentSceneLoadMilliseconds => sceneManager is SceneManager manager && EditorSceneRoot is { } root
        ? manager.GetLoadMilliseconds(root) : null;

    /// <summary>Gets the scene root being edited, ignoring any running play session.</summary>
    public Node? EditorSceneRoot => sceneRoot;

    /// <summary>The loaded hierarchy of an open scene, whether or not it is the current one.</summary>
    /// <param name="assetId">The scene's asset id.</param>
    /// <returns>The scene root, or null when that scene is not loaded.</returns>
    public Node? FindSceneRoot(Guid assetId) => loadedSceneRoots.GetValueOrDefault(assetId);

    /// <summary>
    /// Gets a value indicating whether the panels are currently showing a running play session
    /// rather than the scene being edited.
    /// </summary>
    public bool IsShowingRuntimeScene => runtimeRoot is not null;

    /// <summary>Counts the edits made while a running scene shows; a change means it may differ from the game.</summary>
    public long RuntimeEdits { get; private set; }

    /// <summary>
    /// Points the editor panels at <paramref name="root"/>, the hierarchy of a running play session.
    /// Called again whenever game code loads a different scene, so the tree keeps following the game.
    /// </summary>
    public void ShowRuntimeScene(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (ReferenceEquals(runtimeRoot, root))
        {
            return;
        }

        runtimeRoot = root;
        // Edits to running objects end with the session, so they never dirty the saved scene.
        assetManager.IgnoresAlteration = asset =>
        {
            if (!IsShowingRuntimeScene)
            {
                return false;
            }

            // Counted for any asset: a locked Inspector edits the running scene while another asset is active.
            RuntimeEdits++;
            return asset == CurrentAsset;
        };
        SceneLoaded?.Invoke(runtimeRoot);
        SelectionRestoreRequested?.Invoke(RememberedSelection());
    }

    /// <summary>
    /// Points the editor panels back at the scene being edited. Any value the running game changed
    /// disappears with the session, because play never touched the edited hierarchy.
    /// </summary>
    public void ShowEditorScene()
    {
        if (runtimeRoot is null)
        {
            return;
        }

        runtimeRoot = null;
        SceneLoaded?.Invoke(sceneRoot);
        SelectionRestoreRequested?.Invoke(RememberedSelection());
    }

    Guid? RememberedSelection() =>
        CurrentAsset is not null && selectedNodeIdsByAssetId.TryGetValue(CurrentAsset.Id, out var id)
            ? id
            : null;

    /// <summary>Raised when the scene structure changed and the UI tree should be rebuilt.</summary>
    public event Action<Node?>? SceneLoaded;

    /// <summary>
    /// Raised when an open scene's objects are replaced by rebuilt ones with the same ids: the scene's asset id, the
    /// old root and the new one.
    /// </summary>
    public event Action<Guid, Node, Node>? SceneRebuilt;

    /// <summary>Raised when the previously selected node should be restored.</summary>
    public event Action<Guid?>? SelectionRestoreRequested;

    /// <summary>Raised when a viewport should center its camera on the given node (e.g. scene-tree double-click).</summary>
    public event Action<Node, FrameNodeOptions>? FrameNodeRequested;

    /// <summary>Asks listeners to frame <paramref name="node"/> in their viewport.</summary>
    public void RequestFrameNode(Node node, FrameNodeOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        FrameNodeRequested?.Invoke(node, options);
    }

    /// <summary>
    /// Drops the cached scene root and selection for <paramref name="assetId"/> when its tab is closed.
    /// Prevents unbounded memory growth for projects with many prefabs.
    /// </summary>
    public void CloseAsset(Guid assetId)
    {
        loadedSceneRoots.Remove(assetId);
        selectedNodeIdsByAssetId.Remove(assetId);
        sceneFiles.Remove(assetId);

        if (CurrentAsset?.Id != assetId)
        {
            return;
        }

        // Closing the open scene empties the tree; a host that closed a background tab keeps its view.
        CurrentAsset = null;
        sceneRoot = null;
        SceneLoaded?.Invoke(CurrentSceneRoot);
    }

    /// <summary>Resets all state (called on project reload).</summary>
    public void Reset()
    {
        loadedSceneRoots.Clear();
        selectedNodeIdsByAssetId.Clear();
        sceneFiles.Clear();
        sceneRoot = null;
        runtimeRoot = null;
        CurrentAsset = null;
        SceneLoaded?.Invoke(null);
    }

    /// <summary>
    /// Round-trips every cached scene root through JSON so that Node/Component
    /// instances are rebuilt against the currently-loaded user assembly, keeping unsaved
    /// edits. Scenes without user components are left as they are (see <see cref="SceneRebindRule"/>). Must be
    /// called after user code is recompiled and <see cref="Serializer.ResetOptions"/>
    /// has been invoked — otherwise cached trees keep references to stale Types
    /// from the previous (unloaded) assembly load context.
    /// </summary>
    public void RebindLoadedScenes()
    {
        if (loadedSceneRoots.Count == 0)
        {
            return;
        }

        var assetIds = loadedSceneRoots.Keys.ToArray();
        foreach (var assetId in assetIds)
        {
            RebindScene(assetId);
        }

        // Reading the old instances cached their types again, which would keep the old assembly loaded.
        CollectibleAssemblies.Release([]);

        SceneLoaded?.Invoke(CurrentSceneRoot);
        SelectionRestoreRequested?.Invoke(RememberedSelection());
    }

    void RebindScene(Guid assetId)
    {
        var oldRoot = loadedSceneRoots[assetId];
        if (!SceneRebindRule.NeedsRebind(oldRoot))
        {
            return;
        }

        try
        {
            var newRoot = NodeCloner.DeepClone(oldRoot, loader: assetLoader);
            if (newRoot is null)
            {
                Log.Logger.LogWarning("RebindLoadedScenes: serializer returned null for asset {AssetId}", assetId);
                return;
            }

            loadedSceneRoots[assetId] = newRoot;
            SceneRebuilt?.Invoke(assetId, oldRoot, newRoot);
            if (CurrentAsset?.Id == assetId)
            {
                sceneRoot = newRoot;
            }
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "RebindLoadedScenes: failed to rebind scene for asset {AssetId}", assetId);
        }
    }

    /// <summary>Activates <paramref name="asset"/>, loading its scene root if it is a <see cref="Prefab"/>.</summary>
    public void OpenAsset(Asset? asset)
    {
        CurrentAsset = asset;
        sceneRoot = asset is Prefab prefab ? GetOrLoadSceneRoot(prefab) : null;

        if (asset is Prefab prefabAsset && sceneRoot is null)
        {
            Log.Logger.LogError(
                "SceneTree failed to load prefab asset {AssetId} at {RelativePath}. The scene tree will remain empty",
                prefabAsset.Id,
                prefabAsset.RelativePath);
        }

        // While a play session is running the panels keep showing the running hierarchy; the newly
        // opened asset becomes visible once play stops.
        SceneLoaded?.Invoke(CurrentSceneRoot);
        SelectionRestoreRequested?.Invoke(RememberedSelection());
    }

    /// <summary>Serializes the scene root of <paramref name="asset"/> to disk.</summary>
    public void SaveAsset(Asset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        // An imported prefab's file is the model itself; it is never written.
        if (asset is not Prefab prefab || PrefabOverrideOperations.IsImported(database, prefab.Id))
        {
            return;
        }

        if (prefab is not TemporaryScene && settingsService.Settings is null)
        {
            return;
        }

        try
        {
            if (SerializeScene(prefab.Id) is not { } text)
            {
                return;
            }

            var path = prefab is TemporaryScene ? prefab.RelativePath
                : Path.Combine(settingsService.Settings!.ProjectAbsoluteDir, prefab.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var previous = File.Exists(path) ? File.ReadAllText(path) : null;
            if (!MayWriteScene(prefab, previous))
            {
                return;
            }

            // A file deleted outside Studio took its metadata along, and references use the id in it. Restored first,
            // so the folder watcher never sees the file without it.
            if (previous is null && prefab is not TemporaryScene)
            {
                assetImporter.RestoreMetadata(prefab, path);
            }

            AtomicFile.WriteAllText(path, text);
            if (prefab is not TemporaryScene)
            {
                assetImporter.ReimportNow(path, overwriteExisting: true);
                SceneWritten(prefab.Id, text);
            }

            RefreshInstances(prefab.Id, previous);
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to save scene {RelativePath}", prefab.RelativePath);
            asset.MarkModified();
        }
    }

    /// <summary>The text <see cref="SaveAsset"/> writes for an open scene, or null when its hierarchy is not loaded.</summary>
    /// <param name="assetId">The scene's asset id.</param>
    public string? SerializeScene(Guid assetId) =>
        loadedSceneRoots.TryGetValue(assetId, out var root)
            ? PrefabInstances.Compact(Serializer.Serialize(root), id => PrefabInstances.ReadPrefabJson(database, id))
            : null;

    /// <summary>Replaces an open scene's loaded hierarchy, such as with content recovered after a crash.</summary>
    /// <param name="assetId">The scene's asset id.</param>
    /// <param name="root">The hierarchy that now stands for the scene.</param>
    public void ReplaceSceneRoot(Guid assetId, Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        loadedSceneRoots[assetId] = root;
        if (CurrentAsset?.Id == assetId)
        {
            sceneRoot = root;
        }

        SceneLoaded?.Invoke(CurrentSceneRoot);
        SelectionRestoreRequested?.Invoke(RememberedSelection());
    }

    /// <summary>Updates the instances of a just-saved prefab in the other open scenes, keeping their overrides.</summary>
    /// <param name="prefabId">The prefab that was saved.</param>
    /// <param name="previousJson">The prefab's content before the save, or null when it is new.</param>
    public void RefreshInstances(Guid prefabId, string? previousJson)
    {
        var refreshed = false;
        foreach (var (assetId, root) in loadedSceneRoots.ToList())
        {
            if (assetId != prefabId)
            {
                refreshed |= RefreshScene(assetId, root, prefabId, previousJson);
            }
        }

        if (!refreshed)
        {
            return;
        }

        SceneLoaded?.Invoke(CurrentSceneRoot);
        SelectionRestoreRequested?.Invoke(RememberedSelection());
    }

    // Rebuilds one open scene's instances of the saved prefab; true when the scene changed.
    bool RefreshScene(Guid assetId, Node root, Guid prefabId, string? previousJson)
    {
        try
        {
            if (PrefabInstanceRefresh.Rebuild(root, prefabId, previousJson,
                    id => PrefabInstances.ReadPrefabJson(database, id), assetLoader) is not { } rebuilt)
            {
                return false;
            }

            loadedSceneRoots[assetId] = rebuilt;
            SceneRebuilt?.Invoke(assetId, root, rebuilt);
            if (ReferenceEquals(sceneRoot, root))
            {
                sceneRoot = rebuilt;
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Could not update the prefab instances in scene {AssetId}", assetId);
            return false;
        }
    }

    // ── Selection ────────────────────────────────────────────────────────────

    /// <summary>Persists the selected node for the current asset and notifies listeners.</summary>
    public void SelectNode(Node? node)
    {
        if (CurrentAsset is not null && node is not null)
        {
            selectedNodeIdsByAssetId[CurrentAsset.Id] = node.Id;
        }

        assetManager.OpenNode(node);
    }

    /// <summary>Notifies listeners that the selected node was updated in-place.</summary>
    public void NotifySelectedNodeUpdated() => assetManager.UpdateSelectedNode();

    // ── Node CRUD ─────────────────────────────────────────────────────────────

    /// <summary>Creates a new empty <see cref="Node"/> with a unique name.</summary>
    public Node CreateNode(IEnumerable<string> siblingNames)
        => new() { Name = NodeNaming.GetNextAvailable("Node", siblingNames) };

    /// <summary>Renames <paramref name="node"/>, deduplicating against <paramref name="siblingNames"/>.</summary>
    public void RenameNode(Node node, string requestedName, IEnumerable<string> siblingNames)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.Name = NodeNaming.GetNextAvailable(requestedName, siblingNames);
    }

    /// <summary>
    /// Attaches <paramref name="node"/> as a child of <paramref name="parent"/>
    /// (or as a root when parent is <see langword="null"/>) at <paramref name="index"/>.
    /// Returns the engine-side parent node, or <see langword="null"/> for root.
    /// </summary>
    public void AttachNode(Node node, Node? parent, int index)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (parent is not null)
        {
            var count = parent.Children.Count - (ReferenceEquals(node.Parent, parent) ? 1 : 0);
            var safeIndex = Math.Clamp(index, 0, count);
            parent.Children.Insert(safeIndex, node);
        }
        else
        {
            node.Parent = null;
        }
    }

    /// <summary>Detaches <paramref name="node"/> from its current parent.</summary>
    public void DetachNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.Parent?.Children.Remove(node);
        node.Parent = null;
    }

    /// <summary>
    /// Clones <paramref name="source"/> with <paramref name="newName"/>.
    /// The clone is detached (no parent set).
    /// </summary>
    public Node CloneNode(Node source, string newName) => NodeCloner.Clone(source, newName);

    /// <summary>Copies selected subtrees with fresh ids and shared asset references resolved by the scene loader.</summary>
    public IReadOnlyList<Node> DuplicateNodes(IReadOnlyList<Node> nodes) =>
        NodeDuplication.Copy(nodes, assetLoader, id => PrefabInstances.ReadPrefabJson(database, id));

    /// <summary>Serializes selected subtrees to the JSON clipboard envelope, so they can be pasted elsewhere.</summary>
    /// <param name="nodes">The top-level nodes to copy; their descendants travel with them.</param>
    /// <returns>The clipboard text.</returns>
    public string SerializeNodes(IReadOnlyList<Node> nodes) => NodeClipboard.WriteNodes(nodes);

    /// <summary>
    /// Rebuilds nodes from clipboard JSON as independent copies with fresh ids, keeping references inside each copied
    /// subtree pointing at the copies.
    /// </summary>
    /// <param name="json">The clipboard text written by <see cref="SerializeNodes"/>.</param>
    /// <returns>The copied nodes, or an empty list when the clipboard holds no nodes.</returns>
    public IReadOnlyList<Node> PasteNodes(string json) =>
        NodeClipboard.TryReadNodes(json, assetLoader, out var parsed)
            ? NodeDuplication.Copy(parsed, assetLoader, id => PrefabInstances.ReadPrefabJson(database, id))
            : [];

    /// <summary>Marks the current asset as modified, unless a play session is displayed.</summary>
    public void MarkAssetModified()
    {
        if (CurrentAsset is not null)
        {
            assetManager.AlterAsset(CurrentAsset);
        }
    }

    /// <summary>Notifies listeners that <paramref name="node"/> changed in-place.</summary>
    public void RefreshNode(Node? node)
    {
        assetManager.RefreshNode(node);
        if (node is not null && assetManager.GetSelectedNodeForAsset(CurrentAsset) is { } sel
            && ReferenceEquals(sel, node))
        {
            assetManager.UpdateSelectedNode();
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Searches the loaded tree for a node by ID.</summary>
    public Node? FindNodeById(Guid nodeId)
        => CurrentSceneRoot is not null ? FindNodeById(CurrentSceneRoot, nodeId) : null;

    /// <summary>Searches the hierarchy under <paramref name="current"/> for a node by ID.</summary>
    /// <param name="current">The root to search from.</param>
    /// <param name="id">The node id.</param>
    /// <returns>The node, or null when none has that id.</returns>
    public static Node? FindNodeById(Node current, Guid id)
    {
        if (current.Id == id)
        {
            return current;
        }

        foreach (var child in current.Children)
        {
            var found = FindNodeById(child, id);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    Node? GetOrLoadSceneRoot(Prefab prefab)
    {
        if (loadedSceneRoots.TryGetValue(prefab.Id, out var existing))
        {
            return existing;
        }

        try
        {
            var root = TryLoadWithSceneManager(prefab);
            loadedSceneRoots[prefab.Id] = root;
            TrackSceneFile(prefab);
            Log.Logger.LogDebug(
                "SceneTree loaded prefab root {NodeId} for asset {AssetId} at {RelativePath}",
                root.Id,
                prefab.Id,
                prefab.RelativePath);
            return root;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(
                ex,
                "Failed to load scene tree prefab asset {AssetId} at {RelativePath} via SceneManager. Trying fallback load",
                prefab.Id,
                prefab.RelativePath);
        }

        var fallbackRoot = TryLoadSceneRootFromRelativePath(prefab);
        if (fallbackRoot is not null)
        {
            loadedSceneRoots[prefab.Id] = fallbackRoot;
            TrackSceneFile(prefab);
        }

        return fallbackRoot;
    }

    Node TryLoadWithSceneManager(Prefab prefab)
    {
        return prefab is TemporaryScene
            ? sceneManager.LoadNodeAsync(prefab.RelativePath).GetAwaiter().GetResult()
            : sceneManager.LoadNodeAsync(prefab.Id).GetAwaiter().GetResult();
    }

    Node? TryLoadSceneRootFromRelativePath(Prefab prefab)
    {
        if (settingsService.Settings is null)
        {
            Log.Logger.LogError(
                "Cannot fallback-load scene asset {AssetId} at {RelativePath} because editor settings are unavailable",
                prefab.Id,
                prefab.RelativePath);
            return null;
        }

        var absolutePath = Path.Combine(settingsService.Settings.ProjectAbsoluteDir, prefab.RelativePath);
        if (!File.Exists(absolutePath))
        {
            Log.Logger.LogError(
                "Fallback scene load failed for asset {AssetId}: file does not exist at {AbsolutePath}",
                prefab.Id,
                absolutePath);
            return null;
        }

        try
        {
            var root = sceneManager.LoadNodeAsync(absolutePath).GetAwaiter().GetResult();
            Log.Logger.LogInformation(
                "SceneTree fallback-loaded prefab root {NodeId} for asset {AssetId} from {AbsolutePath}",
                root.Id,
                prefab.Id,
                absolutePath);
            return root;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(
                ex,
                "Fallback SceneManager load failed for scene asset {AssetId} from {AbsolutePath}",
                prefab.Id,
                absolutePath);
        }

        try
        {
            var json = File.ReadAllText(absolutePath, Encoding.UTF8);
            var root = Serializer.LoadData<Node>(json, assetLoader);
            if (root is null)
            {
                Log.Logger.LogError(
                    "Serializer.LoadData returned null during final fallback for scene asset {AssetId} from {AbsolutePath}",
                    prefab.Id,
                    absolutePath);
                return null;
            }

            root.Awake(null);
            Log.Logger.LogInformation(
                "SceneTree final fallback deserialized prefab root {NodeId} for asset {AssetId} from {AbsolutePath}",
                root.Id,
                prefab.Id,
                absolutePath);
            return root;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(
                ex,
                "Final fallback deserialization failed for scene asset {AssetId} from {AbsolutePath}",
                prefab.Id,
                absolutePath);
            return null;
        }
    }
}

/// <summary>Options for framing a node in the viewport.</summary>
public readonly record struct FrameNodeOptions
{
    /// <summary>
    /// When <c>true</c>, the viewport camera should also match the target node's orientation
    /// (useful for camera nodes — lets you "look through" them).
    /// </summary>
    public bool MatchRotation { get; init; }
}

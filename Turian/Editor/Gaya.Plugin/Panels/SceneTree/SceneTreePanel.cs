namespace Gaya.Plugin.Turian;

/// <summary>
/// The scene hierarchy: the open scene's nodes, expandable, with the selected one driving the
/// inspector. A right-click offers rename, delete, copy, paste and node creation.
/// </summary>
sealed partial class SceneTreePanel : IPanel, IDisposable
{
    readonly AssetManager assets;
    readonly RuntimeInspection? runtimeInspection;
    readonly string? documentId;
    readonly TreeViewState state = new() { MultiSelect = true };
    readonly TreeViewState searchState = new() { MultiSelect = true, DefaultExpandedDepth = int.MaxValue };
    readonly List<TreeItem> rows = [];
    readonly Dictionary<Node, string> keysByNode = [];
    readonly Dictionary<string, Node> nodesByKey = [];
    readonly ConditionalWeakTable<Node, RowIdentity> identities = new();
    sealed class RowIdentity(string key) { public string Key { get; } = key; }
    int nextIdentity;

    Node? syncedSelection;
    IReadOnlyList<Node> syncedNodes = [];
    readonly HashSet<string> projectedSelection = [];
    string? projectedActive;
    bool selectionClicked;

    readonly SceneTreeController sceneTree;
    readonly NodeInspectorController inspector;
    readonly PrefabAuthoring prefabs;
    readonly PrefabStage prefabStage;
    readonly SettingsService settings;
    readonly UndoService undo;
    readonly PrefabOverrideOperations overrides;
    readonly ConfirmDialogChrome confirm;
    readonly StudioLocalization localization;
    readonly PrefabLinkClassifier prefabLinks;

    Node? builtFor;
    bool stale = true;
    string? builtLocale;

    bool menuOpen;
    Vector2 menuAt;
    Node? menuNode;
    IClipboard? systemClipboard;
    Vector2 pointer;

    /// <summary>Creates the panel and follows the controller's scene changes.</summary>
    /// <param name="sceneTree">Supplies the hierarchy and receives selection.</param>
    /// <param name="inspector">Told what the user selected.</param>
    /// <param name="assets">Watched so an edit to a node on screen refreshes its row.</param>
    /// <param name="prefabs">Saves a node as a prefab.</param>
    /// <param name="prefabStage">Opens an instance's prefab in prefab mode.</param>
    /// <param name="settings">Locates the open scene's folder, where a new prefab is saved.</param>
    /// <param name="undo">Records every hierarchy edit made here.</param>
    /// <param name="overrides">Unpacks prefab instances.</param>
    /// <param name="confirm">Asks before an edit unpacks a prefab instance.</param>
    /// <param name="localization">Translates the questions asked.</param>
    /// <param name="database">The asset database prefab links are read from.</param>
    /// <param name="cameraSettings">Shared scene view visibility and lock settings.</param>
    /// <param name="adornments">Plugin contributions to hierarchy rows.</param>
    /// <param name="runtimeInspection">The separation between Studio and the running hierarchy.</param>
    /// <param name="documentId">The scene document this panel represents.</param>
    /// <param name="types">What assets become when they are dropped; null means the built-in rules.</param>
    public SceneTreePanel(SceneTreeController sceneTree, NodeInspectorController inspector, AssetManager assets,
        PrefabAuthoring prefabs, PrefabStage prefabStage, SettingsService settings, UndoService undo,
        PrefabOverrideOperations overrides, ConfirmDialogChrome confirm, StudioLocalization? localization,
        AssetDatabase database, EditorCameraSettings? cameraSettings = null, SceneTreeAdornmentCatalog? adornments = null,
        RuntimeInspection? runtimeInspection = null, string? documentId = null, AssetTypeCatalog? types = null)
    {
        this.sceneTree = sceneTree;
        this.runtimeInspection = runtimeInspection;
        this.documentId = documentId;
        prefabLinks = new PrefabLinkClassifier(id => PrefabInstances.ReadPrefabJson(database, id));
        this.types = types ?? new AssetTypeCatalog();
        drops = new SceneAssetDrops(this.types, GayaPlugin.SceneTreePanelId, database, sceneTree);
        this.inspector = inspector;
        this.prefabs = prefabs;
        this.prefabStage = prefabStage;
        this.settings = settings;
        materialDatabase = database;
        this.undo = undo;
        this.overrides = overrides;
        this.confirm = confirm;
        this.localization = localization ?? new StudioLocalization();
        view = cameraSettings?.View ?? new SceneViewSettings();
        this.adornments = adornments ?? new SceneTreeAdornmentCatalog();
        columns = CreateColumns();
        this.adornments.Changed += Invalidate;

        // SceneLoaded covers opening, closing, reloading and the play-mode hierarchy swap; NodeUpdated
        // covers an edit to a node already on screen, such as a rename from the inspector.
        this.assets = assets;
        sceneTree.SceneLoaded += OnSceneLoaded;
        assets.NodeUpdated += OnNodeUpdated;
    }

    void OnSceneLoaded(Node? _) => stale = true;

    void OnNodeUpdated(Node? _) => stale = true;

    /// <summary>Stops following the controller and the asset manager once the tab this tree belongs to is gone.</summary>
    public void Dispose()
    {
        sceneTree.SceneLoaded -= OnSceneLoaded;
        assets.NodeUpdated -= OnNodeUpdated;
        adornments.Changed -= Invalidate;
    }

    /// <summary>A node row carries its node id, so it can be dropped on a reference field.</summary>
    static object? DragPayload(TreeItem item) =>
        item.Tag is Node node ? new ReferenceDragPayload(node.Id, node.Name) : null;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        if (runtimeInspection?.RenderTree(gui, documentId) == true)
        {
            return;
        }

        var root = sceneTree.CurrentSceneRoot;
        if (root is null)
        {
            return;
        }

        if (gui.Pass == Pass.Pass2Render)
        {
            pointer = gui.Input.MousePosition;
        }

        CacheClipboard(gui);

        // Flattening a scene the size of Bistro allocates thousands of rows, so it only happens when
        // the hierarchy changes rather than every frame.
        if (gui.Pass == Pass.Pass1Build)
        {
            frameSearch = search.Trim();
            if (builtLocale != localization.ActiveLocale)
            {
                builtLocale = localization.ActiveLocale;
                stale = true;
            }

            if (adornmentRevision != adornments.Revision)
            {
                frameAdornments = [.. adornments.Entries];
                adornmentRevision = adornments.Revision;
                columns = CreateColumns();
                stale = true;
            }
            PrepareTree(root);
        }

        // The selection flows both ways: the controller wins when something else changed it, and the
        // tree wins when the keyboard moved it. Pushing the controller's value in unconditionally
        // undid every arrow-key move on the next frame.
        if (gui.Pass == Pass.Pass1Build)
        {
            PushSelection();
        }

        SearchBar(gui);
        gui.TreeView(ActiveState, rows, OnClick, DragPayload, Rename, OnEmptyClick,
            columns: columns);

        if (gui.Pass == Pass.Pass2Render)
        {
            PullSelection();
        }

        gui.CascadeMenu(ref menuOpen, menuAt, BuildContextMenu);
    }

    void CacheClipboard(Gui gui)
    {
        if (systemClipboard is null && gui.Platform.TryGet<IClipboard>(out var clipboard))
        {
            systemClipboard = clipboard;
        }
    }

    void PrepareTree(Node root)
    {
        if (stale || !ReferenceEquals(builtFor, root))
        {
            Rebuild(root);
        }
    }

    void PushSelection()
    {
        if (!ReferenceEquals(inspector.SelectedNode, syncedSelection)
            || !inspector.SelectedNodes.SequenceEqual(syncedNodes))
        {
            syncedSelection = inspector.SelectedNode;
            syncedNodes = inspector.SelectedNodes;
            ActiveState.SetSelection(syncedNodes.Select(node => keysByNode.GetValueOrDefault(node)).OfType<string>(),
                syncedSelection is null ? null : keysByNode.GetValueOrDefault(syncedSelection));
            RememberProjection();
            if (ActiveState.SelectedId is { } revealed)
            {
                Reveal(revealed);
            }
        }

    }

    bool CanDrop(object payload) => payload is ScriptDragPayload drop
                    && typeof(Component).IsAssignableFrom(drop.ComponentType)
                || payload is ReferenceDragPayload dragged && (sceneTree.FindNodeById(dragged.Id) is not null
                    || MaterialAssignment.FirstMaterial(dragged.Entries, types, GayaPlugin.SceneTreePanelId) is not null || CanDropAssets(dragged));

    void DrawRowDrop(Gui gui, TreeItem item)
    {
        if (!gui.IsDragging || item.Tag is not Node target)
        {
            return;
        }
        var row = gui.CurrentNode;
        var rect = row.Rect;
        if (rect.Height <= 0f)
        {
            return;
        }
        var mouse = row.ScreenToLocal(gui.Input.MousePosition);
        var position = rect.Contains(mouse) ? (mouse.Y - rect.Y) / rect.Height : 0.5f;
        var destination = NodeDropDestination(target, position);
        Node? dragged = null;

        // Assign the shared boundary to the next row so only one indicator is visible there.
        var hitArea = new Rect(rect.X, rect.Y, rect.W, MathF.BitDecrement(rect.Y + rect.H) - rect.Y);
        var drop = gui.DropTarget(hitArea, $"scene-tree/drop/{item.Id}",
            canAccept: (object payload) =>
            {
                if (view.IsLocked(target))
                {
                    return false;
                }
                dragged = payload is ReferenceDragPayload reference ? sceneTree.FindNodeById(reference.Id) : null;
                return dragged is null ? CanDrop(payload) : CanDropNode(dragged, target, destination.Parent);
            },
            onDrop: payload => Drop(item, payload, position));
        var style = ExcaliburStyles.DroppableArea(gui);
        if (drop.IsAccepted && dragged is not null && destination.Index.HasValue)
        {
            var inset = ThemeTokens.Current.Scale(4f);
            var height = ThemeTokens.Current.Scale(2f);
            var x = Math.Max(rect.X + inset, row.Children[0].InnerRect.X);
            var y = position < 0.25f ? rect.Y : rect.Y + rect.H - height;
            gui.DrawRect(new Rect(x, y, Math.Max(0f, rect.X + rect.W - inset - x), height),
                style.Accepted ?? ThemeTokens.Current.Accent);
        }
        else
        {
            gui.DrawDropIndicator(drop.State, style: style);
        }
    }

    static (Node Parent, int? Index) NodeDropDestination(Node target, float position) =>
        target.Parent is { } parent && position is < 0.25f or > 0.75f
            ? (parent, parent.Children.IndexOf(target) + (position > 0.75f ? 1 : 0)) : (target, null);

    bool CanDropNode(Node dragged, Node target, Node parent)
    {
        if (dragged.Parent is null || view.IsLocked(dragged) || ReferenceEquals(dragged, target))
        {
            return false;
        }
        var moving = inspector.SelectedNodes.Contains(dragged) ? EditableSelection() : [dragged];
        return NodeSelectionOperations.CanReparent(moving, parent);
    }

    void Drop(TreeItem item, object payload, float rowPosition)
    {
        if (DropMaterial(item, payload) || DropAssets(item, payload))
        {
            return;
        }

        if (item.Tag is Node node && !view.IsLocked(node) && payload is ScriptDragPayload drop)
        {
            DropComponent(node, drop.ComponentType);
        }

        DropNode(item, payload, rowPosition);
    }

    /// <summary>A node row dropped at an edge moves beside the target. A center drop makes it a child.</summary>
    void DropNode(TreeItem item, object payload, float rowPosition)
    {
        if (item.Tag is Node target && !view.IsLocked(target) && payload is ReferenceDragPayload dragged
            && sceneTree.FindNodeById(dragged.Id) is { } dropped && !view.IsLocked(dropped))
        {
            var destination = NodeDropDestination(target, rowPosition);
            if (CanDropNode(dropped, target, destination.Parent))
            {
                ReparentSelection(dropped, destination.Parent, destination.Index);
            }
        }
    }

    void DropComponent(Node node, Type type)
    {
        if (!inspector.SelectedNodes.Contains(node))
        {
            inspector.Select(node);
        }

        undo.BeginGesture();
        try
        {
            var editable = inspector.SelectedNodes.Where(selected => !view.IsLocked(selected)).ToArray();
            foreach (var selected in editable)
            {
                undo.RecordObject(selected, "Add Component");
            }

            if (inspector.AddComponents(editable, type))
            {
                Invalidate();
            }
        }
        finally { undo.EndGesture(); }
    }

    /// <summary>Forces a rebuild; call after editing the hierarchy from this panel.</summary>
    public void Invalidate() => stale = true;

    /// <summary>
    /// Opens every row above <paramref name="key"/> and scrolls to it for an external selection.
    /// </summary>
    void Reveal(string key)
    {
        for (var node = nodesByKey.GetValueOrDefault(key)?.Parent; node is not null; node = node.Parent)
        {
            if (keysByNode.TryGetValue(node, out var ancestor)) { ActiveState.SetExpanded(ancestor, true); }
        }

        ActiveState.Reveal();
    }

    void Rebuild(Node root)
    {
        rows.Clear();
        keysByNode.Clear();
        nodesByKey.Clear();
        prefabLinks.Reset();
        (included, matches) = sceneTree.Search(root, frameSearch);
        Append(root);

        builtFor = root;
        stale = false;
        syncedNodes = [];
    }

    /// <summary>
    /// Assigns each node a stable row key independent of its position or serialized id.
    /// </summary>
    void Append(Node root)
    {
        var pending = new Stack<(Node Node, int Depth)>();
        pending.Push((root, 0));
        while (pending.TryPop(out var row))
        {
            var (node, depth) = row;
            var key = identities.GetValue(node, _ => new RowIdentity($"node/{nextIdentity++}")).Key;
            keysByNode[node] = key;
            nodesByKey[key] = node;
            if (frameSearch.Length > 0 && !included.Contains(node)) { continue; }
            var link = prefabLinks.Classify(node);
            rows.Add(new TreeItem(
                key,
                DisplayName(node),
                depth,
                node.Children.Count > 0,
                Icon: PrefabIcon(link),
                Tag: node,
                Tint: matches.Contains(node) ? ThemeTokens.Current.Accent :
                    AdornmentColor(node) ?? Tint(node, link)));

            var children = node.Children.ToList();
            for (var i = 0; i < children.Count; i++)
            {
                pending.Push((children[children.Count - 1 - i], depth + 1));
            }
        }
    }

    void OnClick(TreeViewEvent e)
    {
        if (e.Item.Tag is not Node node)
        {
            return;
        }

        if (e.Button == MouseButton.Right)
        {
            if (!inspector.SelectedNodes.Contains(node))
            {
                Select(node);
            }

            menuNode = node;
            menuAt = pointer;
            menuOpen = true;
            return;
        }

        if (e.Button != MouseButton.Left)
        {
            return;
        }

        selectionClicked = true;
        PullSelection();
    }

    void OnEmptyClick(MouseButton button)
    {
        if (button != MouseButton.Right)
        {
            return;
        }

        menuNode = inspector.SelectedNode ?? sceneTree.CurrentSceneRoot;
        menuAt = pointer;
        menuOpen = true;
    }

    void PullSelection()
    {
        if (!selectionClicked && projectedSelection.SetEquals(ActiveState.SelectedIds)
            && projectedActive == ActiveState.SelectedId) { return; }
        selectionClicked = false;
        var nodes = ActiveState.SelectedIds.Select(id => nodesByKey.GetValueOrDefault(id)).OfType<Node>().ToArray();
        var active = ActiveState.SelectedId is { } key ? nodesByKey.GetValueOrDefault(key) : null;
        if (nodes.SequenceEqual(syncedNodes) && ReferenceEquals(active, syncedSelection))
        {
            RememberProjection();
            return;
        }

        inspector.SelectMany(nodes, active);
        syncedNodes = inspector.SelectedNodes;
        syncedSelection = inspector.SelectedNode;
        ActiveState.SetSelection(syncedNodes.Select(node => keysByNode.GetValueOrDefault(node)).OfType<string>(),
            syncedSelection is null ? null : keysByNode.GetValueOrDefault(syncedSelection));
        RememberProjection();
        if (syncedSelection is not null)
        {
            sceneTree.SelectNode(syncedSelection);
        }
    }

    void RememberProjection()
    {
        projectedSelection.Clear();
        projectedSelection.UnionWith(ActiveState.SelectedIds);
        projectedActive = ActiveState.SelectedId;
    }

    void ReparentSelection(Node dragged, Node target, int? index = null)
    {
        if (view.IsLocked(dragged) || view.IsLocked(target)) { return; }
        if (!inspector.SelectedNodes.Contains(dragged))
        {
            Select(dragged);
        }

        RestructureSelection(() =>
        {
            Operations.Reparent(EditableSelection(), target, index);
            Invalidate();
        });
    }

    void RestructureSelection(Action change)
    {
        var nodes = SelectionService.TopLevelNodes(inspector.SelectedNodes).ToArray();
        var protectedNode = nodes.FirstOrDefault(node => PrefabOwned(node) is not null);
        if (protectedNode is null) { change(); return; }
        var instance = PrefabOwned(protectedNode)!;
        confirm.Ask(localization.T("Unpack Prefab"),
            string.Format(CultureInfo.CurrentCulture,
                localization.T("\"{0}\" is part of the prefab instance \"{1}\". Unpack the instance to change it?"),
                protectedNode.Name, instance.Name), localization.T("Unpack and Continue"), () =>
            {
                undo.BeginGesture();
                try
                {
                    foreach (var node in nodes)
                    {
                        while (PrefabOwned(node) is { } owner)
                        {
                            overrides.Unpack(owner, completely: false);
                        }
                    }

                    change();
                }
                finally { undo.EndGesture(); }
            });
    }

    /// <summary>Imported hierarchies routinely carry unnamed nodes; the type keeps the row readable.</summary>
    /// <summary>Prefab instance roots get an icon: plain, nested, variant, or a broken link when the prefab is gone.</summary>
    static Action<Gui>? PrefabIcon(PrefabLink link)
    {
        var icon = link switch
        {
            PrefabLink.Instance => Icons.PrefabInstance,
            PrefabLink.NestedInstance => Icons.PrefabNested,
            PrefabLink.VariantInstance => Icons.PrefabVariant,
            PrefabLink.Missing => Icons.PrefabMissing,
            _ => null,
        };

        return icon is null ? null : gui => gui.ThemedIcon(icon, ThemeTokens.Current.Text(11));
    }

    /// <summary>Inactive nodes are faint; nodes a prefab provides take the accent, like Unity's blue prefab rows.</summary>
    static GuiColor? Tint(Node node, PrefabLink link)
    {
        var theme = ThemeTokens.Current;
        if (!node.IsActiveInHierarchy)
        {
            return theme.InkFaint;
        }

        return link switch
        {
            PrefabLink.None => null,
            PrefabLink.Missing => theme.Error,
            _ => theme.Accent,
        };
    }

    // An unnamed node shows its type in brackets; the template and the type name are translated, the node is not.
    string DisplayName(Node node) =>
        string.IsNullOrWhiteSpace(node.Name) ? localization.T("({0})", localization.T(node.GetType().Name)) : node.Name;
}

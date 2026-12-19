namespace Gaya.Plugin.Turian;

sealed partial class SceneTreePanel
{
    void BuildContextMenu(FlyoutBuilder menu)
    {
        var node = menuNode;
        if (node is not null && view.IsLocked(node)) { return; }
        var isRoot = node is not null && node.Parent is null;

        menu.Item(localization.T("Rename"), () => BeginRename(node), enabled: node is not null && !isRoot);
        menu.Item(localization.T("Delete"), DeleteSelected, enabled: HasEditableSelection);
        menu.Item(localization.T("Duplicate"), DuplicateSelected, enabled: HasEditableSelection);
        BuildMoveMenu(menu, node);
        menu.Separator();
        BuildClipboardMenu(menu, node);
        menu.Separator();
        menu.Item(localization.T("New Node"), () => Create(node, asChild: false), enabled: node is not null);
        menu.Item(localization.T("New Child Node"), () => Create(node, asChild: true), enabled: node is not null);
        menu.Separator();
        BuildPrefabMenu(menu, node, isRoot);
    }

    void BuildMoveMenu(FlyoutBuilder menu, Node? node)
    {
        menu.Item(localization.T("Move Up"), () => Restructure(node!, () => MoveBy(node!, -1)),
            enabled: node?.Parent is { } above && above.Children.IndexOf(node) > 0);
        menu.Item(localization.T("Move Down"), () => Restructure(node!, () => MoveBy(node!, 1)),
            enabled: node?.Parent is { } below && below.Children.IndexOf(node) < below.Children.Count - 1);
    }

    void BuildClipboardMenu(FlyoutBuilder menu, Node? node)
    {
        var canPaste = CanPaste && node is not null;
        menu.Item(localization.T("Cut"), CutSelected, enabled: HasEditableSelection);
        menu.Item(localization.T("Copy"), CopySelected, enabled: HasEditableSelection);
        menu.Item(localization.T("Paste"), () => Paste(node, asChild: false), enabled: canPaste);
        menu.Item(localization.T("Paste as Child"), () => Paste(node, asChild: true), enabled: canPaste);
    }

    void BuildPrefabMenu(FlyoutBuilder menu, Node? node, bool isRoot)
    {
        menu.Item(localization.T("Create Prefab"), () => CreatePrefab(node), enabled: node is not null && !isRoot);
        menu.Item(localization.T("Open Prefab"), () => prefabStage.OpenPrefab(node!),
            enabled: node?.PrefabInstance is not null && !overrides.IsImportedInstance(node));
        menu.Item(localization.T("Unpack Prefab"), () => Unpack(node, completely: false),
            enabled: node?.PrefabInstance is not null);
        menu.Item(localization.T("Unpack Prefab Completely"), () => Unpack(node, completely: true),
            enabled: node?.PrefabInstance is not null);
    }

    /// <summary>Whether a node other than the scene root is selected, so an edit has a target.</summary>
    public bool HasEditableSelection => inspector.SelectedNodes.Any(node => node.Parent is not null && !view.IsLocked(node));

    /// <summary>Removes the selected node. What the panel's Delete shortcut runs.</summary>
    public void DeleteSelected() => RestructureSelection(() =>
    {
        Operations.Delete(EditableSelection());
        Invalidate();
    });

    /// <summary>Starts the in-place rename of the selected node. What the panel's F2 shortcut runs.</summary>
    public void RenameSelected() => BeginRename(inspector.SelectedNode);

    /// <summary>Clones the selected node beside itself. What the panel's Duplicate shortcut runs.</summary>
    public void DuplicateSelected()
    {
        var clones = Operations.Duplicate(EditableSelection());
        if (clones.Count == 0)
        {
            return;
        }

        Invalidate();
        inspector.SelectMany(clones);
    }

    void BeginRename(Node? node)
    {
        if (node is null || view.IsLocked(node) || keysByNode.GetValueOrDefault(node) is not { } key)
        {
            return;
        }

        ActiveState.BeginRename(key, node.Name);
    }

    void Rename(TreeItem item, string name)
    {
        if (item.Tag is not Node node || view.IsLocked(node) || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        undo.RecordObject(node, "Rename");
        sceneTree.RenameNode(node, name, SiblingNames(node.Parent, except: node));
        sceneTree.MarkAssetModified();
        sceneTree.RefreshNode(node);
        Invalidate();
    }

    void Unpack(Node? node, bool completely)
    {
        if (node is null)
        {
            return;
        }

        overrides.Unpack(node, completely);
        Invalidate();
    }

    /// <summary>
    /// Runs a change to where <paramref name="node"/> sits in the hierarchy. A node its prefab provides must stay where
    /// the prefab puts it, as in Unity, so the instance is unpacked first when the user agrees.
    /// </summary>
    void Restructure(Node node, Action change)
    {
        if (PrefabOwned(node) is not { } instance)
        {
            change();
            return;
        }

        confirm.Ask(localization.T("Unpack Prefab"),
            string.Format(CultureInfo.CurrentCulture,
                localization.T("\"{0}\" is part of the prefab instance \"{1}\". Unpack the instance to change it?"),
                node.Name, instance.Name),
            localization.T("Unpack and Continue"),
            () =>
            {
                // One step: undo repacks the instance and reverts the change together. Each instance level above the
                // node is unpacked, so a nested prefab's object becomes plain too.
                undo.BeginGesture();
                try
                {
                    while (PrefabOwned(node) is { } owner)
                    {
                        overrides.Unpack(owner, completely: false);
                    }

                    change();
                }
                finally
                {
                    undo.EndGesture();
                }
            });
    }

    void MoveBy(Node node, int offset)
    {
        if (node.Parent is not { } parent)
        {
            return;
        }

        var index = parent.Children.IndexOf(node);
        var destination = index + offset;
        if (index < 0 || destination < 0 || destination >= parent.Children.Count)
        {
            return;
        }

        undo.RecordObject(parent, offset < 0 ? "Move Up" : "Move Down");
        parent.Children.Move(index, destination);
        sceneTree.MarkAssetModified();
        Invalidate();
    }

    /// <summary>The instance whose prefab provides <paramref name="node"/>, or null when the node is its own.</summary>
    Node? PrefabOwned(Node node) =>
        PrefabOverrideOperations.InstanceOf(node) is { } instance && !ReferenceEquals(instance, node)
        && overrides.DiffFor(node)?.Added.Contains(node.Id) != true
            ? instance
            : null;

    /// <summary>Saves the node as a prefab beside the open scene; the node becomes an instance of it.</summary>
    void CreatePrefab(Node? node)
    {
        if (node?.Parent is null || sceneTree.CurrentAsset is not { } scene || settings.Settings is not { } project)
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.Combine(project.ProjectAbsoluteDir, scene.RelativePath))!;
        if (prefabs.CreatePrefab(node, directory) is null)
        {
            Log.Logger.LogWarning("Could not save {Node} as a prefab", node.Name);
            return;
        }

        sceneTree.MarkAssetModified();
        sceneTree.RefreshNode(node);
        Invalidate();
    }

    /// <summary>Copies the selected subtrees to the system clipboard. What the panel's Copy shortcut runs.</summary>
    public void CopySelected() => CopyToClipboard(EditableSelection());

    /// <summary>Copies the selected subtrees, then deletes them, as the panel's Cut shortcut runs.</summary>
    public void CutSelected()
    {
        // Deleting without a clipboard would lose the nodes, so a cut only happens once the copy is written.
        if (CopyToClipboard(EditableSelection()))
        {
            DeleteSelected();
        }
    }

    /// <summary>Pastes the clipboard beside the selected node. What the panel's Paste shortcut runs.</summary>
    public void PasteSelected() => Paste(inspector.SelectedNode ?? sceneTree.CurrentSceneRoot, asChild: false);

    /// <summary>Whether the system clipboard holds a node hierarchy that can be pasted.</summary>
    public bool CanPaste => systemClipboard is not null && NodeClipboard.HoldsNodes(systemClipboard.GetClipboardText());

    /// <summary>The selected nodes that can be copied: everything but the scene root, descendants folded into parents.</summary>
    IReadOnlyList<Node> EditableSelection() =>
        [.. SelectionService.TopLevelNodes(inspector.SelectedNodes).Where(node => node.Parent is not null && !view.IsLocked(node))];

    bool CopyToClipboard(IReadOnlyList<Node> nodes)
    {
        if (nodes.Count == 0 || systemClipboard is null)
        {
            return false;
        }

        systemClipboard.SetClipboardText(sceneTree.SerializeNodes(nodes));
        return true;
    }

    void Paste(Node? target, bool asChild)
    {
        if (target is null || view.IsLocked(target) || systemClipboard is null)
        {
            return;
        }

        var clones = sceneTree.PasteNodes(systemClipboard.GetClipboardText());
        if (clones.Count == 0)
        {
            return;
        }

        AttachPasted(clones, target, asChild);
    }

    void AttachPasted(IReadOnlyList<Node> clones, Node target, bool asChild, string label = "Paste")
    {
        Operations.Paste(clones, target, asChild, label);
        Invalidate();
        inspector.SelectMany(clones);
        if (asChild && keysByNode.GetValueOrDefault(target) is { } key)
        {
            ActiveState.SetExpanded(key, true);
        }
    }

    void Create(Node? reference, bool asChild)
    {
        if (reference is null || view.IsLocked(reference))
        {
            return;
        }

        var parent = ParentFor(reference, asChild);
        var node = sceneTree.CreateNode(SiblingNames(parent));

        undo.RecordObject(parent, "Create Node");
        sceneTree.AttachNode(node, parent, parent.Children.Count);
        sceneTree.MarkAssetModified();
        Invalidate();
        ExpandCreated(parent, asChild);
        Select(node);
    }

    // The node a new node goes under: the reference itself when it is a child, else its parent (or itself at the root).
    static Node ParentFor(Node reference, bool asChild) => asChild ? reference : reference.Parent ?? reference;

    // A new child only shows when its parent's row is expanded, so expand it.
    void ExpandCreated(Node parent, bool asChild)
    {
        if (asChild && keysByNode.GetValueOrDefault(parent) is { } key)
        {
            ActiveState.SetExpanded(key, true);
        }
    }

    static IEnumerable<string> SiblingNames(Node? parent, Node? except = null) =>
        parent is null ? [] : parent.Children.Where(child => !ReferenceEquals(child, except)).Select(child => child.Name);

    void Select(Node node)
    {
        syncedSelection = node;
        sceneTree.SelectNode(node);
        inspector.Select(node);
    }

    NodeSelectionOperations Operations => selectionOperations ??= new(sceneTree, inspector, undo);
    NodeSelectionOperations? selectionOperations;

}

namespace Turian.Editor.Core;

/// <summary>
/// Stateful controller that owns the current selection and exposes
/// component CRUD operations. No UI dependencies.
/// </summary>
public sealed class NodeInspectorController
{
    readonly AssetManager assetManager;
    readonly SceneViewSettings? viewSettings;

    /// <summary>Gets the currently selected Node, or null if no node is selected.</summary>
    public Node? SelectedNode => NodeOf(SelectedObject);

    /// <summary>The shared ordered selection used by the hierarchy, viewport and inspector.</summary>
    public SelectionService Selection { get; } = new();

    /// <summary>All selected scene nodes, including the owners of selected components.</summary>
    public IReadOnlyList<Node> SelectedNodes => [.. Selection.Objects.Select(NodeOf).OfType<Node>().Distinct()];

    /// <summary>
    /// The object handed to <see cref="Select"/>, whatever its type. A shell that can edit
    /// project-level objects — the app settings, say — reads this when
    /// <see cref="SelectedNode"/> is null.
    /// </summary>
    public object? SelectedObject => Selection.ActiveObject;

    /// <summary>Raised after selection or component list changes.</summary>
    public event Action? SelectionChanged;

    /// <summary>
    /// Initializes a new instance of the <see cref="NodeInspectorController"/> class.
    /// </summary>
    /// <param name="assetManager">The asset manager used for persistence operations.</param>
    /// <param name="build">Supplies the loaded user assemblies; without one only the app domain's are offered.</param>
    /// <param name="viewSettings">The shared Scene view layer locks.</param>
    public NodeInspectorController(AssetManager assetManager, BuildManager? build = null,
        SceneViewSettings? viewSettings = null)
    {
        this.assetManager = assetManager;
        this.build = build;
        this.viewSettings = viewSettings;
        Selection.Changed += () => SelectionChanged?.Invoke();
        if (viewSettings is not null)
        {
            viewSettings.LocksChanged += OnLocksChanged;
        }
    }

    readonly BuildManager? build;

    /// <summary>
    /// Returns an <see cref="Action{T}"/> that marks the engine dirty after
    /// a member mutation. Pass this to <see cref="MemberValueAccessor.SetValue"/>
    /// or <see cref="MemberValueAccessor.TrySetValue"/> from the UI layer.
    /// </summary>
    /// <returns>An action that notifies the system of mutations to the specified target.</returns>
    public Action<object> CreateMutationNotifier() => NotifyMutation;

    /// <summary>
    /// Selects the specified target object, updating the current selection state.
    /// </summary>
    /// <param name="target">The object to select. Can be a Node, Component, or null to clear selection.</param>
    public void Select(object? target)
    {
        var node = NodeOf(target);
        if (node is not null && viewSettings?.CanSelect(node) == false)
        {
            return;
        }

        Selection.Select(target);
    }

    /// <summary>Replaces the selection with selectable objects and chooses an active object.</summary>
    public void SelectMany(IEnumerable<object> targets, object? active = null) =>
        Selection.SetObjects(targets.Where(CanSelect), active);

    /// <summary>Selects, adds or toggles a node according to the viewport's modifier keys.</summary>
    public void SelectNode(Node? node, bool additive = false, bool toggle = false)
    {
        if (node is null)
        {
            if (!additive && !toggle)
            {
                ClearSelection();
            }

            return;
        }
        if (!CanSelect(node))
        {
            return;
        }

        if (toggle)
        {
            Selection.Toggle(node);
        }
        else if (additive)
        {
            Selection.Add(node);
        }
        else
        {
            Select(node);
        }
    }

    /// <summary>Notifies listeners that the selected objects' structure changed without replacing the selection.</summary>
    public void RefreshSelection() => SelectionChanged?.Invoke();

    bool CanSelect(object target) => NodeOf(target) is not { } node || viewSettings?.CanSelect(node) != false;

    static Node? NodeOf(object? target) => target switch
    {
        Node node => node,
        Component { IsAttached: true } component => component.Node,
        _ => null,
    };

    void OnLocksChanged()
    {
        SelectMany(Selection.Objects, SelectedObject);
    }

    /// <summary>Clears the current selection, setting both SelectedObject and SelectedNode to null.</summary>
    public void ClearSelection() => Select(null);

    /// <summary>
    /// Instantiates and attaches <paramref name="componentType"/> to <see cref="SelectedNode"/>.
    /// </summary>
    /// <param name="componentType">The type of component to add to the selected node.</param>
    /// <returns>True if the component was successfully added; otherwise, false.</returns>
    public bool AddComponent(Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        if (SelectedNode is null)
        {
            return false;
        }

        if (!typeof(Component).IsAssignableFrom(componentType))
        {
            return false;
        }

        if (!ComponentRegistry.CanAddTo(SelectedNode, componentType))
        {
            return false;
        }

        try
        {
            if (Activator.CreateInstance(componentType) is not Component instance)
            {
                return false;
            }

            SelectedNode.AddComponent(instance);
            NotifyNodeChanged();
            return true;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to add component {Type}", componentType.FullName);
            return false;
        }
    }

    /// <summary>Adds the component to every supplied node when it is addable to all of them.</summary>
    public bool AddComponents(IReadOnlyList<Node> nodes, Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        if (nodes.Count == 0 || !typeof(Component).IsAssignableFrom(componentType)
            || nodes.Any(node => !ComponentRegistry.CanAddTo(node, componentType)))
        {
            return false;
        }

        try
        {
            var instances = nodes.Select(_ => (Component)Activator.CreateInstance(componentType)!).ToArray();
            for (var i = 0; i < nodes.Count; i++)
            {
                nodes[i].AddComponent(instances[i]);
                NotifyMutation(nodes[i]);
            }
            RefreshSelection();
            return true;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to add component {Type}", componentType.FullName);
            return false;
        }
    }

    /// <summary>
    /// Copies the serialized values of <paramref name="source"/> onto <paramref name="target"/>, which must be a
    /// component of the same type. The target keeps its id, node and position.
    /// </summary>
    /// <param name="target">The component receiving the values.</param>
    /// <param name="source">The component whose values are copied.</param>
    /// <returns>True when the values were applied.</returns>
    public bool ApplyComponentValues(Component target, Component source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);

        if (target.Node is null || target.GetType() != source.GetType())
        {
            return false;
        }

        ObjectState.Capture(source).ApplyValues(target);
        NotifyMutation(target);
        return true;
    }

    /// <summary>
    /// Adds a new component of <paramref name="source"/>'s type to <see cref="SelectedNode"/> and copies its values,
    /// as Unity's "Paste Component as New" does.
    /// </summary>
    /// <param name="source">The copied component supplying the type and values.</param>
    /// <returns>The new component, or null when it could not be added.</returns>
    public Component? PasteComponentAsNew(Component source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (SelectedNode is not { } node)
        {
            return null;
        }

        var type = source.GetType();
        if (!ComponentRegistry.CanAddTo(node, type))
        {
            return null;
        }

        try
        {
            if (Activator.CreateInstance(type) is not Component instance)
            {
                return null;
            }

            ObjectState.Capture(source).ApplyValues(instance);
            node.AddComponent(instance);
            NotifyNodeChanged();
            return instance;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to paste component {Type}", type.FullName);
            return null;
        }
    }

    /// <summary>Returns components matching a representative's type and occurrence across the supplied nodes.</summary>
    public static IReadOnlyList<Component> MatchingComponents(IReadOnlyList<Node> nodes, Component representative)
    {
        var type = representative.GetType();
        if (representative.Node is not { } owner)
        {
            return [];
        }

        var occurrence = owner.Components.Where(component => component.GetType() == type)
            .ToList().IndexOf(representative);
        if (occurrence < 0)
        {
            return [];
        }

        return [.. nodes.Select(node => node.Components.Where(component => component.GetType() == type)
            .ElementAtOrDefault(occurrence)).OfType<Component>()];
    }

    /// <summary>Removes matching components from all supplied nodes and refreshes their inspector sections.</summary>
    public void RemoveComponents(IReadOnlyList<Node> nodes, Component representative)
    {
        foreach (var component in MatchingComponents(nodes, representative))
        {
            if (component.Node is not { } node)
            {
                continue;
            }

            if (node.RemoveComponent(component))
            {
                NotifyMutation(node);
            }
        }
        RefreshSelection();
    }

    /// <summary>Moves each matching component one position in its owner's list.</summary>
    public void MoveComponents(IReadOnlyList<Node> nodes, Component representative, bool up)
    {
        foreach (var component in MatchingComponents(nodes, representative))
        {
            var node = component.Node!;
            var index = node.Components.IndexOf(component);
            var destination = index + (up ? -1 : 1);
            if (destination < 0 || destination >= node.Components.Count)
            {
                continue;
            }

            node.Components.RemoveAt(index);
            node.Components.Insert(destination, component);
            NotifyMutation(node);
        }
        RefreshSelection();
    }

    /// <summary>
    /// Removes the specified component from the selected node.
    /// </summary>
    /// <param name="component">The component to remove from the selected node.</param>
    /// <returns>True if the component was successfully removed; otherwise, false.</returns>
    /// <exception cref="ArgumentNullException">Thrown when the component is null.</exception>
    public bool RemoveComponent(Component component)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (SelectedNode is null)
        {
            return false;
        }

        try
        {
            if (!SelectedNode.RemoveComponent(component))
            {
                return false;
            }

            NotifyNodeChanged();
            return true;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to remove component {Type}", component.GetType().FullName);
            return false;
        }
    }

    /// <summary>
    /// Moves the specified component up one position in the component list.
    /// </summary>
    /// <param name="component">The component to move up.</param>
    public void MoveComponentUp(Component component)
    {
        if (SelectedNode is null)
        {
            return;
        }

        var idx = SelectedNode.Components.IndexOf(component);
        if (idx <= 0)
        {
            return;
        }

        SelectedNode.Components.RemoveAt(idx);
        SelectedNode.Components.Insert(idx - 1, component);
        NotifyNodeChanged();
    }

    /// <summary>
    /// Moves the specified component down one position in the component list.
    /// </summary>
    /// <param name="component">The component to move down.</param>
    public void MoveComponentDown(Component component)
    {
        if (SelectedNode is null)
        {
            return;
        }

        var idx = SelectedNode.Components.IndexOf(component);
        if (idx < 0 || idx >= SelectedNode.Components.Count - 1)
        {
            return;
        }

        SelectedNode.Components.RemoveAt(idx);
        SelectedNode.Components.Insert(idx + 1, component);
        NotifyNodeChanged();
    }

    /// <summary>
    /// Returns filtered component types for the current node.
    /// Safe to call off the UI thread.
    /// </summary>
    /// <param name="searchText">Optional text to filter components by name or menu path.</param>
    /// <param name="targets">Nodes shown by a locked Inspector; the shared selection when omitted.</param>
    /// <param name="includeIncompatible">Whether to include incompatible types (marked with <see cref="ComponentTypeDescriptor.IsAddable"/> = <c>false</c>).</param>
    /// <returns>An enumerable collection of component type descriptors matching the search criteria.</returns>
    public IEnumerable<ComponentTypeDescriptor> GetAvailableComponents(string? searchText = null,
        IReadOnlyList<Node>? targets = null, bool includeIncompatible = false)
    {
        var nodes = targets ?? SelectedNodes;
        if (nodes.Count == 0)
        {
            return [];
        }

        var filter = SearchFilter(searchText);

        return ComponentRegistry.GetAvailableTypes(LoadedAssemblies())
            .Where(t => ComponentRegistry.MatchesSearch(t, filter))
            .Select(t => new ComponentTypeDescriptor(t, nodes.All(node => ComponentRegistry.CanAddTo(node, t))))
            .Where(d => includeIncompatible || d.IsAddable)
            .OrderBy(d => d.MenuPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase);
    }

    static string SearchFilter(string? searchText) => searchText?.Trim() ?? string.Empty;

    IEnumerable<ReflectionAssembly> LoadedAssemblies() => build?.LoadedAssemblies ?? AppDomain.CurrentDomain.GetAssemblies();

    /// <summary>
    /// Notifies the asset manager of mutations to the specified target.
    /// </summary>
    /// <param name="target">The target object that was mutated (Node or Component).</param>
    void NotifyMutation(object target)
    {
        var node = target switch
        {
            Node n => n,
            Component { IsAttached: true } c => c.Node,
            _ => null
        };
        if (node is not null)
        {
            assetManager.RefreshNode(node);
            assetManager.UpdateSelectedNode();
        }

        assetManager.AlterAssetIfOpened();
    }

    /// <summary>
    /// Notifies the asset manager that the selected node has changed and raises the SelectionChanged event.
    /// </summary>
    void NotifyNodeChanged()
    {
        if (SelectedNode is not null)
        {
            assetManager.RefreshNode(SelectedNode);
            assetManager.UpdateSelectedNode();
        }

        assetManager.AlterAssetIfOpened();
        SelectionChanged?.Invoke();
    }
}

namespace Turian.Editor.Core;

/// <summary>Controls the environment shown by the editor's Scene view.</summary>
[Gaya.EditorSetting("Scene Viewer", Id = "gaya.turian.sceneViewer")]
public sealed class SceneViewSettings
{
    readonly ConditionalWeakTable<Node, NodeState> nodes = new();
    bool hasHiddenNodes;
    bool hasLockedNodes;

    sealed class NodeState
    {
        public bool Hidden;
        public bool Locked;
    }

    /// <summary>The rendering layers shown by the Scene view.</summary>
    public LayerMask VisibleLayers { get; set; } = LayerMask.Everything;

    /// <summary>The rendering layers excluded from selection, picking and transform interaction.</summary>
    public LayerMask LockedLayers
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            LocksChanged?.Invoke();
        }
    }

    /// <summary>Raised when layer locks change, so existing selections can be cleared.</summary>
    public event Action? LocksChanged;

    /// <summary>Raised when a node's Scene view visibility or lock changes.</summary>
    public event Action? Changed;

    /// <summary>Whether this node is visible before considering its ancestors.</summary>
    public bool IsLocallyVisible(Node node) => !nodes.TryGetValue(node, out var state) || !state.Hidden;

    /// <summary>Whether this node is locked before considering its ancestors.</summary>
    public bool IsLocallyLocked(Node node) => nodes.TryGetValue(node, out var state) && state.Locked;

    /// <summary>Whether this node and its ancestors are visible in the Scene view.</summary>
    public bool IsVisible(Node node)
    {
        if (!hasHiddenNodes)
        {
            return true;
        }

        for (var current = node; current is not null; current = current.Parent)
        {
            if (!IsLocallyVisible(current))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Whether this node or an ancestor is locked in the Scene view.</summary>
    public bool IsLocked(Node node)
    {
        if (!hasLockedNodes)
        {
            return false;
        }

        for (var current = node; current is not null; current = current.Parent)
        {
            if (IsLocallyLocked(current))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Changes this node's local Scene view visibility.</summary>
    public void SetVisible(Node node, bool visible)
    {
        if (IsLocallyVisible(node) == visible)
        {
            return;
        }
        nodes.GetValue(node, static _ => new NodeState()).Hidden = !visible;
        hasHiddenNodes = true;
        Changed?.Invoke();
    }

    /// <summary>Changes this node's local Scene view interaction lock.</summary>
    public void SetLocked(Node node, bool locked)
    {
        if (IsLocallyLocked(node) == locked)
        {
            return;
        }
        nodes.GetValue(node, static _ => new NodeState()).Locked = locked;
        hasLockedNodes = true;
        LocksChanged?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>Whether a node permits selection and transform interaction.</summary>
    public bool CanSelect(Node node) => !node.IsDestroyed && !IsLocked(node) && !LockedLayers.Contains(node.RenderLayer);

    /// <summary>Changes the visibility of one rendering layer.</summary>
    public void SetVisible(int index, bool visible)
    {
        var bit = LayerMask.FromLayer(index);
        VisibleLayers = visible ? VisibleLayers | bit : VisibleLayers & ~bit;
    }

    /// <summary>Changes the interaction lock of one rendering layer.</summary>
    public void SetLocked(int index, bool locked)
    {
        var bit = LayerMask.FromLayer(index);
        LockedLayers = locked ? LockedLayers | bit : LockedLayers & ~bit;
    }

    /// <summary>Gets or sets normalized linear RGB channels for empty pixels in Studio's Scene view.</summary>
    [Gaya.EditorSetting("Empty Sky Color", Description = "Background color for the Scene view.")]
    [ColorUsage]
    public Vector3 EmptySkyColor { get; set; } = new(0.39f, 0.58f, 0.93f);
}

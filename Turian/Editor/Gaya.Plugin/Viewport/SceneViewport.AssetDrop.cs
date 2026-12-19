namespace Gaya.Plugin.Turian;

/// <summary>The Scene viewport's drop of assets that become nodes: a live preview on the surface under the pointer, then placement.</summary>
sealed partial class SceneViewport
{
    readonly SceneSurfacePicker surfaces;
    readonly AssetTypeCatalog types;
    readonly SceneAssetDrops drops;

    Node? dropPreview;
    DroppableAsset<Node>[] dropAssets = [];
    DroppableAsset<Node>[] dropPlaced = [];
    (Transform Root, Bounds Bounds)[] dropFrames = [];
    Node? dropSurface;

    /// <summary>Offers the viewport as a drop target and keeps the preview in step with the drag.</summary>
    DropTargetState OfferAssetDrop(Gui gui, Rect rect)
    {
        if (OfferMaterialDrop(gui, rect) is { } materialState)
        {
            return materialState;
        }

        // A drop target marks every foreign payload rejected, which would outline the view while a dock tab is dragged.
        if (!gui.TryPeekPayload<ReferenceDragPayload>(out _))
        {
            drops.Forget();
            DiscardDropPreview();
            return DropTargetState.None;
        }

        var result = gui.DropTarget<ReferenceDragPayload>("scene/assetDrop", canAccept: CanAcceptAssetDrop,
            onDrop: _ => PlaceDroppedAssets());
        if (result.IsAccepted && sceneTree.CurrentSceneRoot is { } root)
        {
            UpdateDropPreview(gui, rect, root, result.Payload);
        }
        else
        {
            DiscardDropPreview();
        }

        return result.State;
    }

    bool CanAcceptAssetDrop(ReferenceDragPayload payload) =>
        isActive() && !playMode.IsActive && sceneTree.CurrentSceneRoot is { } root
        && !cameraSettings.View.IsLocked(root) && drops.In(payload.Entries).Count > 0;

    void UpdateDropPreview(Gui gui, Rect rect, Node root, ReferenceDragPayload payload)
    {
        DroppableAsset<Node>[] offered = [.. drops.In(payload.Entries)];
        if (dropPreview is null || !offered.SequenceEqual(dropAssets))
        {
            BuildDropPreview(root, offered);
        }

        if (service is null || DropRay(gui.Input.MousePosition, rect, service.Camera) is not { } ray)
        {
            return;
        }

        var tools = cameraSettings.Tools;
        var hit = tools.SurfaceSnap ? surfaces.Pick(root, ray, cameraSettings.View) : null;
        var (surface, point, normal) = ModelPlacement.Resolve(hit, ray, service.Camera.FarPlane);
        if (SnapActive)
        {
            point = ModelPlacement.SnapToGrid(point, normal, tools.TranslationSnap);
        }

        dropSurface = surface;
        for (var i = 0; i < dropPreview!.Children.Count; i++)
        {
            dropPreview.Children[i].Transform = dropFrames[i].Root.AddParent(
                ModelPlacement.OnSurface(point, normal, dropFrames[i].Bounds, tools.AlignToSurface));
        }

        service.PreviewRoot = dropPreview;
    }

    // Outside the rect is the keyboard drag, which aims through the middle of the view.
    Ray? DropRay(Vector2 pointer, Rect rect, ICamera camera) => CameraMath.ScreenPointToRay(camera,
        rect.Contains(pointer) ? new Vector2(pointer.X - rect.X, pointer.Y - rect.Y) : ViewportSize * 0.5f, ViewportSize);

    void BuildDropPreview(Node root, DroppableAsset<Node>[] offered)
    {
        var container = new Node { Name = "__DropPreview" };
        var built = new List<DroppableAsset<Node>>();
        foreach (var asset in offered)
        {
            if (drops.CreatePreview(asset) is not { } node)
            {
                continue;
            }

            // Where the file saved the root is not where it lands, so its position never offsets it from the pointer.
            node.Position = Vector3.Zero;
            node.Parent = container;
            built.Add(asset);
        }

        container.AwakeLike(root);
        // Recorded once: the file's own root transform and the extent of everything it draws, in model space.
        dropFrames = [.. container.Children.Select(child => (child.Transform, SceneBounds.Of(child, surfaces)))];

        dropPreview = container;
        dropAssets = offered;
        dropPlaced = [.. built];
    }

    void DiscardDropPreview()
    {
        var discarded = dropPreview;
        dropPreview = null;
        dropAssets = [];
        dropPlaced = [];
        dropFrames = [];
        dropSurface = null;
        if (service is not null)
        {
            service.PreviewRoot = null;
        }

        discarded?.DestroyImmediate();
    }

    /// <summary>Places fresh copies of the previewed assets where the preview stands, under the node that was hit, as one undo step.</summary>
    void PlaceDroppedAssets()
    {
        if (dropPreview is null || sceneTree.CurrentSceneRoot is not { } root)
        {
            DiscardDropPreview();
            return;
        }

        var parent = ModelPlacement.ParentFor(
            cameraSettings.Tools.ParentToSurface && IsUnder(dropSurface, root) ? dropSurface : null, root,
            cameraSettings.View);
        var parentWorld = parent.GlobalTransform;
        // The preview ran no scripts, so what is placed is built again, complete, with ids of its own.
        var nodes = new List<Node>();
        for (var i = 0; i < dropPlaced.Length; i++)
        {
            if (drops.Create(dropPlaced[i]) is { } node)
            {
                node.Transform = dropPreview.Children[i].GlobalTransform.RemoveParent(parentWorld);
                nodes.Add(node);
            }
        }

        new NodeSelectionOperations(sceneTree, inspector, undo).Paste(nodes, parent, asChild: true,
            label: SceneAssetDrops.Label(dropPlaced));
        inspector.SelectMany(nodes);
        // Raises the asset manager's node-updated event, which marks the Scene Tree rows stale.
        sceneTree.NotifySelectedNodeUpdated();
        DiscardDropPreview();
    }

    static bool IsUnder(Node? node, Node root)
    {
        for (; node is not null; node = node.Parent)
        {
            if (ReferenceEquals(node, root))
            {
                return true;
            }
        }

        return false;
    }
}

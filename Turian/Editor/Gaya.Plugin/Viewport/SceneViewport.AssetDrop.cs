namespace Gaya.Plugin.Turian;

/// <summary>The Scene viewport's drop of model assets: a live preview on the surface under the pointer, then placement.</summary>
sealed partial class SceneViewport
{
    readonly SceneSurfacePicker surfaces;

    Node? dropPreview;
    (Guid Id, string Name)[] dropModels = [];
    (Transform Root, Bounds Bounds)[] dropFrames = [];
    Node? dropSurface;

    /// <summary>Offers the viewport as a drop target and keeps the preview in step with the drag.</summary>
    DropTargetState OfferAssetDrop(Gui gui, Rect rect)
    {
        // A drop target marks every foreign payload rejected, which would outline the view while a dock tab is dragged.
        if (!gui.TryPeekPayload<ReferenceDragPayload>(out _))
        {
            DiscardDropPreview();
            return DropTargetState.None;
        }

        var result = gui.DropTarget<ReferenceDragPayload>("scene/assetDrop", canAccept: CanAcceptAssetDrop,
            onDrop: _ => PlaceDroppedModels());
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
        && !cameraSettings.View.IsLocked(root) && (payload.Entries?.Any(IsModel) ?? false);

    static bool IsModel(AssetEntry entry) => entry.AssetMetadata is ModelAsset model && model.Id != Guid.Empty;

    static (Guid Id, string Name)[] ModelsIn(IReadOnlyList<AssetEntry>? entries) =>
    [
        .. (entries ?? []).Where(IsModel).Select(static entry =>
            (((ModelAsset)entry.AssetMetadata!).Id, Path.GetFileNameWithoutExtension(entry.AbsolutePath))),
    ];

    void UpdateDropPreview(Gui gui, Rect rect, Node root, ReferenceDragPayload payload)
    {
        var models = ModelsIn(payload.Entries);
        if (dropPreview is null || !models.SequenceEqual(dropModels))
        {
            BuildDropPreview(root, models);
        }

        // Outside the rect is the keyboard drag, which aims through the middle of the view.
        var pointer = gui.Input.MousePosition;
        var local = rect.Contains(pointer) ? new Vector2(pointer.X - rect.X, pointer.Y - rect.Y) : ViewportSize * 0.5f;
        if (service is null || CameraMath.ScreenPointToRay(service.Camera, local, ViewportSize) is not { } ray)
        {
            return;
        }

        var (surface, point, normal) = ModelPlacement.Resolve(surfaces.Pick(root, ray, cameraSettings.View), ray,
            service.Camera.FarPlane);
        dropSurface = surface;
        for (var i = 0; i < dropPreview!.Children.Count; i++)
        {
            dropPreview.Children[i].Transform =
                dropFrames[i].Root.AddParent(ModelPlacement.OnSurface(point, normal, dropFrames[i].Bounds));
        }

        service.PreviewRoot = dropPreview;
    }

    void BuildDropPreview(Node root, (Guid Id, string Name)[] models)
    {
        var container = new Node { Name = "__DropPreview" };
        foreach (var (id, name) in models)
        {
            ModelPlacement.CreateModelNode(assets, id, name).Parent = container;
        }

        container.AwakeLike(root);
        // Recorded once: the file's own root transform and the extent of everything it draws, in model space.
        dropFrames = [.. container.Children.Select(child => (child.Transform, HierarchyBounds(child)))];

        dropPreview = container;
        dropModels = models;
    }

    Bounds HierarchyBounds(Node model)
    {
        var union = Bounds.Empty;
        foreach (var component in Node.GetComponentsInChildren<ModelComponent>(model))
        {
            var local = ModelBoundsUtility.ComputeLocalBounds(component, loadModels: false, out _);
            if (component.Mesh is not { IsEmpty: false })
            {
                local = surfaces.LocalBounds(component.ModelAssetId);
            }

            union = union.Encapsulate(ModelBoundsUtility.ToWorldBounds(local, component.Node!.GlobalTransform.Matrix4X4()));
        }

        return union;
    }

    void DiscardDropPreview()
    {
        dropPreview = null;
        dropModels = [];
        dropFrames = [];
        dropSurface = null;
        if (service is not null)
        {
            service.PreviewRoot = null;
        }
    }

    /// <summary>Moves the preview's nodes under the node that was hit as one undo step and selects them.</summary>
    void PlaceDroppedModels()
    {
        if (dropPreview is null || sceneTree.CurrentSceneRoot is not { } root)
        {
            DiscardDropPreview();
            return;
        }

        var parent = ModelPlacement.ParentFor(IsUnder(dropSurface, root) ? dropSurface : null, root,
            cameraSettings.View);
        var parentWorld = parent.GlobalTransform;
        var nodes = dropPreview.Children.ToArray();
        foreach (var node in nodes)
        {
            var local = node.GlobalTransform.RemoveParent(parentWorld);
            sceneTree.DetachNode(node);
            node.Transform = local;
        }

        new NodeSelectionOperations(sceneTree, inspector, undo).Paste(nodes, parent, asChild: true,
            label: "Place Model");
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

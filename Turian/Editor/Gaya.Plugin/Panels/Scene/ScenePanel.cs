namespace Gaya.Plugin.Turian;

/// <summary>
/// One scene tab's viewport: a transform-gizmo toolbar over the rendered scene, under a breadcrumb back to the scene
/// while a prefab is open in prefab mode, and a bar that settles a conflict with the file on disk. Falls back to naming
/// the tab's document when its asset is not a scene.
/// </summary>
sealed class ScenePanel(SceneViewport viewport, SceneTreeController sceneTree,
    NodeInspectorController inspector, SceneDocument document, PrefabStage prefabStage,
    AssetWorkspace? workspace = null)
    : IPanel, ISuspendablePanel, IDisposable
{
    static ThemeTokens Theme => ThemeTokens.Current;

    static float ToolbarHeight => Theme.RowHeight + Theme.Gap;
    readonly SceneToolbar toolbar = new(viewport, () =>
    {
        if (inspector.SelectedNode is { } selected)
        {
            sceneTree.RequestFrameNode(selected);
        }
    });

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        if (sceneTree.CurrentSceneRoot is null)
        {
            DrawDocumentPlaceholder(gui);
            return;
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            if (prefabStage.Trail.Count > 0)
            {
                Breadcrumb(gui);
            }

            if (document.Wrapper.Conflict is { } conflict)
            {
                ConflictBar(gui, conflict);
            }

            toolbar.Render(gui);

            using (gui.Node().Expand().Enter())
            {
                viewport.Render(gui);
            }
        }
    }

    /// <summary>The viewport's transform gizmo, which the panel's W / E / R shortcuts switch modes on.</summary>
    public TransformGizmo Gizmo => viewport.Gizmo;

    /// <summary>Turns grid and interval snapping on or off. What the panel's Y shortcut runs.</summary>
    public void ToggleSnapping() => viewport.ToggleSnapping();

    /// <summary>Turns surface snapping on or off. What the panel's Shift+Y shortcut runs.</summary>
    public void ToggleSurfaceSnapping() => viewport.ToggleSurfaceSnapping();

    /// <summary>Rests the selection on the first surface below it. What the panel's End shortcut runs.</summary>
    public void SnapToFloor() => viewport.SnapToFloor();

    /// <summary>Moves the Scene camera once in the requested navigation direction.</summary>
    public void MoveCamera(int direction) => viewport.MoveCamera(direction);

    /// <summary>Frames the selected node in the viewport. What the panel's F shortcut runs.</summary>
    public void FrameSelected()
    {
        if (sceneTree.CurrentSceneRoot is null)
        {
            return;
        }

        if (inspector.SelectedNode is not { } node)
        {
            return;
        }

        sceneTree.RequestFrameNode(node);
    }

    void DrawDocumentPlaceholder(Gui gui)
    {
        if (document.Wrapper.Asset is not { } asset)
        {
            return;
        }

        gui.DrawText(document.Wrapper.DisplayTitle, Theme.FontSizeSubtitle, Theme.Ink, centerInRect: false);
        gui.DrawText(asset.RelativePath, Theme.FontSizeSmall, Theme.InkDim, centerInRect: false);
        gui.DrawText(asset is Prefab ? viewport.Text.T("Loading the scene…") : viewport.Text.T("Asset editor (S4)"), Theme.FontSizeSmall,
            Theme.InkDim, centerInRect: false);
    }

    /// <summary>The documents prefab mode came from, each a way back, then the prefab being edited.</summary>
    void Breadcrumb(Gui gui)
    {
        var trail = prefabStage.Trail;
        var returnTo = -1;

        using (gui.Node(-1, ToolbarHeight, "scene/breadcrumb").ExpandWidth().Direction(Axis.Horizontal)
                   .Padding(6f, 3f).Gap(4f).AlignContentY(0.5f).Enter())
        {
            gui.DrawBackgroundRect(Theme.Panel);

            for (var i = 0; i < trail.Count; i++)
            {
                if (Button(gui, trail[i].Title, $"scene/breadcrumb/{i}", selected: false))
                {
                    returnTo = i;
                }

                gui.ThemedIcon(Icons.CaretRight, Theme.FontSizeTiny, 0.5f);
            }

            gui.ThemedIcon(Icons.SceneNode, Theme.FontSizeSmall);
            gui.DrawText(document.Title, Theme.FontSizeSmall, Theme.Ink, centerInRect: false);
        }

        if (returnTo >= 0)
        {
            prefabStage.Return(returnTo);
        }
    }

    void ConflictBar(Gui gui, string conflict)
    {
        var overwrite = false;
        var reload = false;
        using (gui.Node(-1, ToolbarHeight, "scene/conflict").ExpandWidth().Direction(Axis.Horizontal)
                   .Padding(6f, 3f).Gap(8f).AlignContentY(0.5f).Enter())
        {
            gui.DrawBackgroundRect(Theme.Panel);
            gui.ThemedIcon(Icons.LogWarning, Theme.FontSizeSmall);
            gui.DrawText(viewport.Text.T(conflict), Theme.FontSizeSmall, Theme.Ink, centerInRect: false);
            overwrite = Button(gui, viewport.Text.T("Overwrite"), "scene/conflict/overwrite", selected: false);
            reload = Button(gui, viewport.Text.T("Reload"), "scene/conflict/reload", selected: false);
        }

        if (overwrite)
        {
            workspace?.Save(document.Wrapper, overwrite: true);
        }
        else if (reload)
        {
            workspace?.Reload(document.Wrapper);
        }
    }

    static bool Button(Gui gui, string label, string id, bool selected)
    {
        using (gui.Node(gui.MeasureTextWidth(label, Theme.FontSizeSmall) + Theme.Padding * 2f, Theme.RowHeight, id)
                   .AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();

            if (selected)
            {
                gui.DrawBackgroundRect(Theme.AccentFill, 3f);
            }
            else if (hot)
            {
                gui.DrawBackgroundRect(Theme.Hover, 3f);
            }

            gui.DrawText(label, Theme.FontSizeSmall, selected ? Theme.Ink : Theme.InkDim);
            return hot && interactable.OnClick();
        }
    }

    /// <inheritdoc />
    public void Suspend() => viewport.Suspend();

    /// <inheritdoc />
    public void Dispose() => viewport.Dispose();
}

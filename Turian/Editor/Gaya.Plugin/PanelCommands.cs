namespace Gaya.Plugin.Turian;

/// <summary>
/// The commands that belong to one panel and only fire while it has focus — Delete in the scene tree
/// removes a node, Delete in the asset browser removes a file. Each one reaches its panel through
/// <see cref="IPanelAccessor"/>, so the binding is declared here rather than inside the panel and is
/// listed in the keybindings editor whether or not the panel has ever been opened.
/// </summary>
static class PanelCommands
{
    /// <summary>Registers every panel-scoped command with its default binding.</summary>
    /// <param name="context">The registration surface handed to the plugin.</param>
    public static void Register(IPluginContext context)
    {
        SceneTree(context);
        Assets(context);
        Viewport(context);
        AssetPackages(context);
    }

    static void AssetPackages(IPluginContext context)
    {
        var panelId = GayaPlugin.AssetPackagesPanelId;

        Add(context, panelId, KeyboardKey.Delete, new CommandDescriptor(
            "gaya.turian.assetPackages.delete", L("Asset Packages: Remove Assignment"),
            services => Panel<AssetPackagesPanel>(services, panelId)?.DeleteSelected(),
            services => Panel<AssetPackagesPanel>(services, panelId)?.CanDelete ?? false)
        { MenuLabel = L("Remove Assignment") });

        Add(context, panelId, KeyboardKey.F2, new CommandDescriptor(
            "gaya.turian.assetPackages.rename", L("Asset Packages: Rename Package"),
            services => Panel<AssetPackagesPanel>(services, panelId)?.RenameSelected(),
            services => Panel<AssetPackagesPanel>(services, panelId)?.CanRename ?? false)
        { MenuLabel = L("Rename Package") });
    }

    static void SceneTree(IPluginContext context)
    {
        var panelId = GayaPlugin.SceneTreePanelId;

        Add(context, panelId, KeyboardKey.F, new CommandDescriptor(
            "gaya.turian.sceneTree.search", L("Scene Tree: Search"),
            services => Panel<SceneTreePanel>(services, panelId)?.FocusSearch())
        { MenuLabel = L("Search") }, KeyModifiers.Ctrl);

        Add(context, panelId, KeyboardKey.Delete, new CommandDescriptor(
            "gaya.turian.sceneTree.delete", L("Scene Tree: Delete Node"),
            services => Panel<SceneTreePanel>(services, panelId)?.DeleteSelected(),
            services => Panel<SceneTreePanel>(services, panelId)?.HasEditableSelection ?? false)
        { MenuLabel = L("Delete Node") });

        Add(context, panelId, KeyboardKey.F2, new CommandDescriptor(
            "gaya.turian.sceneTree.rename", L("Scene Tree: Rename Node"),
            services => Panel<SceneTreePanel>(services, panelId)?.RenameSelected(),
            services => Panel<SceneTreePanel>(services, panelId)?.HasEditableSelection ?? false)
        { MenuLabel = L("Rename Node") });

        Add(context, panelId, KeyboardKey.D, new CommandDescriptor(
            "gaya.turian.sceneTree.duplicate", L("Scene Tree: Duplicate Node"),
            services => Panel<SceneTreePanel>(services, panelId)?.DuplicateSelected(),
            services => Panel<SceneTreePanel>(services, panelId)?.HasEditableSelection ?? false)
        { MenuLabel = L("Duplicate Node") }, KeyModifiers.Ctrl);

        Add(context, panelId, KeyboardKey.C, new CommandDescriptor(
            "gaya.turian.sceneTree.copy", L("Scene Tree: Copy Node"),
            services => Panel<SceneTreePanel>(services, panelId)?.CopySelected(),
            services => Panel<SceneTreePanel>(services, panelId)?.HasEditableSelection ?? false)
        { MenuLabel = L("Copy Node") }, KeyModifiers.Ctrl);

        Add(context, panelId, KeyboardKey.X, new CommandDescriptor(
            "gaya.turian.sceneTree.cut", L("Scene Tree: Cut Node"),
            services => Panel<SceneTreePanel>(services, panelId)?.CutSelected(),
            services => Panel<SceneTreePanel>(services, panelId)?.HasEditableSelection ?? false)
        { MenuLabel = L("Cut Node") }, KeyModifiers.Ctrl);

        Add(context, panelId, KeyboardKey.V, new CommandDescriptor(
            "gaya.turian.sceneTree.paste", L("Scene Tree: Paste Node"),
            services => Panel<SceneTreePanel>(services, panelId)?.PasteSelected(),
            services => Panel<SceneTreePanel>(services, panelId)?.CanPaste ?? false)
        { MenuLabel = L("Paste Node") }, KeyModifiers.Ctrl);
    }

    static void Assets(IPluginContext context)
    {
        var panelId = GayaPlugin.AssetsPanelId;

        AssetAction(context, KeyboardKey.C, "copy", L("Assets: Copy"), L("Copy"), panel => panel.CopySelected(), KeyModifiers.Ctrl);
        AssetAction(context, KeyboardKey.X, "cut", L("Assets: Cut"), L("Cut"), panel => panel.CutSelected(), KeyModifiers.Ctrl);
        AssetAction(context, KeyboardKey.V, "paste", L("Assets: Paste"), L("Paste"), panel => panel.PasteSelected(), KeyModifiers.Ctrl);
        AssetAction(context, KeyboardKey.A, "selectAll", L("Assets: Select All"), L("Select All"), panel => panel.SelectAll(), KeyModifiers.Ctrl);
        AssetAction(context, KeyboardKey.F, "search", L("Assets: Search"), L("Search"), panel => panel.FocusSearch(), KeyModifiers.Ctrl);
        AssetAction(context, KeyboardKey.Slash, "searchSlash", L("Assets: Search"), L("Search"), panel => panel.FocusSearch());
        AssetAction(context, KeyboardKey.Escape, "clearFilters", L("Assets: Clear Filters"), L("Clear Filters"), panel => panel.ClearFilters());

        Add(context, panelId, KeyboardKey.Delete, new CommandDescriptor(
            "gaya.turian.assets.delete", L("Assets: Delete"),
            services => Panel<AssetBrowserPanel>(services, panelId)?.DeleteSelected(),
            services => Panel<AssetBrowserPanel>(services, panelId)?.HasSelection ?? false)
        { MenuLabel = L("Delete") });

        Add(context, panelId, KeyboardKey.F2, new CommandDescriptor(
            "gaya.turian.assets.rename", L("Assets: Rename"),
            services => Panel<AssetBrowserPanel>(services, panelId)?.RenameSelected(),
            services => Panel<AssetBrowserPanel>(services, panelId)?.HasSelection ?? false)
        { MenuLabel = L("Rename") });

        Add(context, panelId, KeyboardKey.D, new CommandDescriptor(
            "gaya.turian.assets.duplicate", L("Assets: Duplicate"),
            services => Panel<AssetBrowserPanel>(services, panelId)?.DuplicateSelected(),
            services => Panel<AssetBrowserPanel>(services, panelId)?.HasSelection ?? false)
        { MenuLabel = L("Duplicate") }, KeyModifiers.Ctrl);

        Add(context, panelId, KeyboardKey.C, new CommandDescriptor(
            "gaya.turian.assets.copyPath", L("Assets: Copy Path"),
            services => Panel<AssetBrowserPanel>(services, panelId)?.CopySelectedPath(relative: false),
            services => Panel<AssetBrowserPanel>(services, panelId)?.HasSelection ?? false)
        { MenuLabel = L("Copy Path") }, KeyModifiers.Ctrl | KeyModifiers.Alt);

        Add(context, panelId, KeyboardKey.C, new CommandDescriptor(
            "gaya.turian.assets.copyRelativePath", L("Assets: Copy Relative Path"),
            services => Panel<AssetBrowserPanel>(services, panelId)?.CopySelectedPath(relative: true),
            services => Panel<AssetBrowserPanel>(services, panelId)?.HasSelection ?? false)
        { MenuLabel = L("Copy Relative Path") }, KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Shift);
    }

    static void AssetAction(IPluginContext context, KeyboardKey key, string id, string title, string label,
        Action<AssetBrowserPanel> action, KeyModifiers modifiers = KeyModifiers.None) =>
        Add(context, GayaPlugin.AssetsPanelId, key, new CommandDescriptor(
            "gaya.turian.assets." + id, title,
            services =>
            {
                if (Panel<AssetBrowserPanel>(services, GayaPlugin.AssetsPanelId) is { } panel)
                {
                    action(panel);
                }
            })
        { MenuLabel = label }, modifiers);

    /// <summary>
    /// The viewport's transform and navigation bindings fire only while the Scene panel has focus.
    /// </summary>
    static void Viewport(IPluginContext context)
    {
        var panelId = GayaPlugin.ViewportPanelId;

        Add(context, panelId, KeyboardKey.F, new CommandDescriptor(
            "gaya.turian.viewport.frameSelected", L("Scene View: Frame Selected"),
            services => Panel<ScenePanel>(services, panelId)?.FrameSelected())
        { MenuLabel = L("Frame Selected") });

        GizmoMode(context, panelId, "translate", L("Scene View: Move Tool"), L("Move Tool"), TransformGizmoMode.Translate, KeyboardKey.W);
        GizmoMode(context, panelId, "rotate", L("Scene View: Rotate Tool"), L("Rotate Tool"), TransformGizmoMode.Rotate, KeyboardKey.E);
        GizmoMode(context, panelId, "scale", L("Scene View: Scale Tool"), L("Scale Tool"), TransformGizmoMode.Scale, KeyboardKey.R);
        GizmoMode(context, panelId, "select", L("Scene View: Select Tool"), L("Select Tool"), TransformGizmoMode.Select, KeyboardKey.Q);
        GizmoMode(context, panelId, "combined", L("Scene View: All Tool"), L("All Tool"), TransformGizmoMode.Combined, KeyboardKey.T);
        ViewportAction(context, panelId, KeyboardKey.Y, "toggleSnapping", L("Scene View: Toggle Snapping"),
            L("Toggle Snapping"), panel => panel.ToggleSnapping());
        ViewportAction(context, panelId, KeyboardKey.Y, "toggleSurfaceSnapping", L("Scene View: Toggle Surface Snapping"),
            L("Toggle Surface Snapping"), panel => panel.ToggleSurfaceSnapping(), KeyModifiers.Shift);
        ViewportAction(context, panelId, KeyboardKey.End, "snapToFloor", L("Scene View: Snap to Floor"),
            L("Snap to Floor"), panel => panel.SnapToFloor());
        SceneNavigationBindings.Register(context);
    }

    static void ViewportAction(IPluginContext context, string panelId, KeyboardKey key, string id, string title,
        string label, Action<ScenePanel> action, KeyModifiers modifiers = KeyModifiers.None) =>
        Add(context, panelId, key, new CommandDescriptor(
            $"gaya.turian.viewport.{id}", title,
            services =>
            {
                if (Panel<ScenePanel>(services, panelId) is { } panel)
                {
                    action(panel);
                }
            })
        { MenuLabel = label }, modifiers);

    static void GizmoMode(IPluginContext context, string panelId, string id, string title, string label,
        TransformGizmoMode mode, KeyboardKey key) =>
        Add(context, panelId, key, new CommandDescriptor(
            $"gaya.turian.viewport.{id}", title,
            services =>
            {
                if (Panel<ScenePanel>(services, panelId) is { } panel)
                {
                    panel.Gizmo.Mode = mode;
                }
            })
        { MenuLabel = label });

    static void Add(IPluginContext context, string panelId, KeyboardKey key,
        CommandDescriptor command, KeyModifiers modifiers = KeyModifiers.None)
    {
        context.Commands.Register(command);
        context.Shortcuts.Add(new KeyBinding(command.Id, key, modifiers, panelId));
    }

    /// <summary>The panel a command acts on, or null before the workbench has created it.</summary>
    static T? Panel<T>(IServiceProvider services, string panelId) where T : class, IPanel =>
        services.GetService<IPanelAccessor>()?.Panel(panelId) as T;
}

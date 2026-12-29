namespace Gaya.Plugin.Turian;

public sealed partial class GayaPlugin
{
    static void RegisterPanels(IPluginContext context)
    {
        SceneDocumentPanels.Register(context);

        var inspectorInstances = new InspectorInstances(context.Panels);
        inspectorInstances.RegisterInitial(InspectorPanelId);
        context.Services.AddSingleton(inspectorInstances);

        context.Commands.Register(new CommandDescriptor(
            "gaya.turian.inspector.new", L("Window: New Inspector"),
            static sp => sp.GetRequiredService<IShellHost>().ShowPanel(
                sp.GetRequiredService<InspectorInstances>().CreateAdditional()))
        { MenuLabel = L("New Inspector") });
        context.Menus.Add(new MenuItemDescriptor(MenuIds.View, "gaya.turian.inspector.new", "8"));

        context.Panels.Register(new PanelDescriptor(
            AssetsPanelId, L("Assets"), PanelPlacement.Bottom,
            static sp => new AssetBrowserPanel(
                sp.GetRequiredService<AssetFileSystem>(),
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<AssetOpenService>(),
                sp.GetRequiredService<AssetInspectionService>(),
                sp.GetRequiredService<NodeInspectorController>(),
                sp.GetRequiredService<AssetRevealService>(),
                sp.GetRequiredService<AssetCreationCatalog>(),
                sp.GetRequiredService<AssetBrowserSettings>(),
                sp.GetRequiredService<IEditorSettings>(),
                sp.GetRequiredService<AssetTypeCatalog>(),
                sp.GetRequiredService<PrefabAuthoring>(),
                sp.GetRequiredService<AssetFileOperations>(),
                sp.GetRequiredService<BricksController>(),
                sp.GetRequiredService<ConfirmDialogChrome>(),
                sp.GetRequiredService<BuildManager>(),
                sp.GetService<IEditorRenderBackend>()?.CreateThumbnailRenderer(sp.GetRequiredService<IRenderDevice>(),
                    sp.GetRequiredService<AssetDatabase>(), sp.GetRequiredService<AssetPreviewCatalog>()),
                sp.GetRequiredService<AssetImporter>(),
                new AssetLabelService(sp.GetRequiredService<AssetImporter>(), sp.GetRequiredService<UndoService>()),
                sp.GetRequiredService<AssetDatabase>(),
                sp.GetRequiredService<FileDialogChrome>(),
                fileIcons: sp.GetService<IFileIcons>(),
                terminals: sp.GetService<ITerminals>()))
        { ViewMenuPath = ["Game Development"] });

        context.Panels.Register(new PanelDescriptor(
            OutputPanelId, L("Output"), PanelPlacement.Bottom,
            static sp => new OutputPanel(
                sp.GetRequiredService<ILogger>(),
                sp.GetRequiredService<OutputPanelSettings>(),
                sp.GetRequiredService<OutputLogBridge>(),
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<IFocusTracker>(),
                sp.GetRequiredService<StudioLocalization>(),
                sp.GetRequiredService<OutputRevealService>(),
                sp.GetRequiredService<FileDialogChrome>(),
                sp.GetRequiredService<ISourceOpener>()))
        { ViewMenuPath = ["Game Development"] });

        context.Panels.Register(new PanelDescriptor(
            TasksPanelId, L("Background Tasks"), PanelPlacement.Bottom,
            static sp => new BackgroundTasksPanel(
                sp.GetRequiredService<BackgroundTaskManager>(), sp.GetRequiredService<StudioLocalization>()))
        { OpenByDefault = false, ViewMenuPath = ["Game Development"] });

        context.Panels.Register(new PanelDescriptor(
            ShortcutsPanelId, L("Shortcuts"), PanelPlacement.Center,
            static sp => new ShortcutsPanel(
                sp.GetRequiredService<IShortcutService>(),
                sp.GetRequiredService<ICommandCatalog>(),
                sp.GetRequiredService<IPanelAccessor>(),
                sp.GetRequiredService<StudioLocalization>()))
        { OpenByDefault = false, ViewMenuPath = ["Game Development"] });

        context.Panels.Register(new PanelDescriptor(
            BuildProfilesPanelId, L("Build Profiles"), PanelPlacement.Center,
            static sp => new BuildProfilesPanel(
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<AssetInspectionService>(),
                sp.GetRequiredService<AssetAutoSave>(),
                sp.GetRequiredService<UndoService>(),
                sp.GetRequiredService<BuildDeliverySession>(),
                new ReferenceDrawer(
                    sp.GetRequiredService<ReferencePicker>(),
                    sp.GetRequiredService<NodeInspectorController>(),
                    sp.GetRequiredService<AssetRevealService>()),
                sp.GetRequiredService<BuildManager>(),
                sp.GetRequiredService<BackgroundTaskRunner>(),
                sp.GetRequiredService<UnsavedWork>(),
                () => sp.GetRequiredService<IShellHost>().ShowPanel(AssetPackagesPanelId),
                sp.GetRequiredService<StudioLocalization>()))
        { OpenByDefault = false, ViewMenuPath = ["Game Development", "Build"] });

        context.Panels.Register(new PanelDescriptor(
            AssetPackagesPanelId, L("Asset Packages"), PanelPlacement.Center,
            static sp => new AssetPackagesPanel(
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<BuildDeliverySession>(),
                sp.GetRequiredService<BuildManager>(),
                sp.GetRequiredService<BackgroundTaskRunner>(),
                sp.GetRequiredService<UnsavedWork>(),
                sp.GetRequiredService<AssetRevealService>(),
                id => sp.GetRequiredService<IShellHost>().ShowPanel(id),
                sp.GetRequiredService<ILogger>(),
                sp.GetRequiredService<StudioLocalization>(),
                sp.GetService<IFileIcons>()))
        { OpenByDefault = false, ViewMenuPath = ["Game Development", "Build"] });
    }

    static void RegisterTestPanel(IPluginContext context) => context.Panels.Register(new PanelDescriptor(
        TestRunnerPanelId, L("Test Runner"), PanelPlacement.Center,
        static sp => new TestRunnerPanel(sp.GetRequiredService<SettingsService>(),
            sp.GetRequiredService<BackgroundTaskRunner>(), sp.GetRequiredService<PlayModeService>(),
            sp.GetRequiredService<BuildManager>(), sp.GetRequiredService<UnsavedWork>(),
            sp.GetRequiredService<ILogger>(), sp.GetRequiredService<StudioLocalization>()))
    { OpenByDefault = false, ViewMenuPath = ["Game Development", "Build"] });
}

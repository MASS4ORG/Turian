namespace Turian.Tests;

/// <summary>The clipboard and prefab sections of a component's context menu.</summary>
[Collection(SerialTests.Name)]
public sealed class InspectorComponentMenuTests
{
    const BindingFlags instanceMembers = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>A component the prefab provides but the instance changed offers revert and apply.</summary>
    [Fact]
    public void OverriddenComponentOffersRevertAndApply()
    {
        var items = Menu(added: false, overridden: true);

        Assert.Equal(["Revert Component", "Apply Component to Prefab"], Text(items));
        Assert.All(items, static item => Assert.True(item.Enabled));
    }

    /// <summary>A component the instance added offers removal only: there is nothing to apply back.</summary>
    [Fact]
    public void AddedComponentOffersRemovalOnly()
    {
        var items = Menu(added: true, overridden: false);

        Assert.Equal(["Remove Added Component"], Text(items));
    }

    /// <summary>A component with neither overrides nor additions leaves the prefab section out.</summary>
    [Fact]
    public void UnchangedComponentHasNoPrefabActions() => Assert.Empty(Menu(added: false, overridden: false));

    /// <summary>The clipboard items follow what the system clipboard holds, and Copy fills it.</summary>
    [Fact]
    public void ClipboardItemsFollowTheCopiedComponent()
    {
        var clipboard = new MemoryClipboard();
        using var panel = Panel();
        typeof(InspectorPanel).GetField("systemClipboard", instanceMembers)!.SetValue(panel, clipboard);
        var component = new MenuComponent();

        var empty = ClipboardItems(panel, component);
        Assert.Equal(["Copy Component", "Paste Component Values", "Paste Component as New"], Text(empty));
        Assert.True(empty[0].Enabled);
        Assert.False(empty[1].Enabled);
        Assert.False(empty[2].Enabled);

        empty[0].Action!();
        Assert.True(NodeClipboard.HoldsComponent(clipboard.Contents));

        Assert.All(ClipboardItems(panel, component), static item => Assert.True(item.Enabled));
    }

    /// <summary>The Add Component menu shows incompatible components disabled rather than hiding them.</summary>
    [Fact]
    public void AddComponentMenuDisablesIncompatibleComponents()
    {
        var assets = new AssetManager();
        var inspector = new NodeInspectorController(assets);
        var database = new AssetDatabase();
        var loader = Substitute.For<IAssetLoader>();
        var sceneTree = new SceneTreeController(assets, new SettingsService(), null!, loader,
            Substitute.For<ISceneManager>(), database);
        var undo = new UndoService(sceneTree, inspector, assets, loader);
        var operations = new PrefabOverrideOperations(sceneTree, undo, null!, database, loader);
        using var panel = new InspectorPanel(inspector, assets, new ReferencePicker(null!, null!, null!), null!, null!,
            new InspectorSettings(), null!, null!, undo, null!, operations, null!, database);
        var node = new Node();
        node.AddComponent(new LightComponent());
        typeof(InspectorPanel).GetField("frameNodes", instanceMembers)!.SetValue(panel, new List<Node> { node });

        var menu = new FlyoutBuilder();
        typeof(InspectorPanel).GetMethod("BuildAddComponentMenu", instanceMembers)!.Invoke(panel, [menu]);
        var rendering = Items(menu).Single(static item => item.Content.Label == "Rendering").Submenu!;
        var light = rendering.Single(static item => item.Content.Label == "Light");
        var model = rendering.Single(static item => item.Content.Label == "Model");

        Assert.False(light.Enabled);
        Assert.True(model.Enabled);
    }

    /// <summary>Builds the menu the panel opens for a component, then returns the items it added.</summary>
    static List<FlyoutItem> Menu(bool added, bool overridden)
    {
        using var panel = Panel();
        var menu = new FlyoutBuilder();
        var component = new MenuComponent();
        new Node { PrefabInstance = new PrefabInstance { Source = new AssetReference<Prefab>(Guid.NewGuid()) } }
            .AddComponent(component);
        typeof(InspectorPanel).GetMethod("BuildComponentPrefabMenu", instanceMembers)!
            .Invoke(panel, [menu, component, added, overridden]);
        return Items(menu);
    }

    /// <summary>Builds the clipboard section of the component menu.</summary>
    static List<FlyoutItem> ClipboardItems(InspectorPanel panel, Component component)
    {
        var menu = new FlyoutBuilder();
        typeof(InspectorPanel).GetMethod("BuildComponentClipboardMenu", instanceMembers)!
            .Invoke(panel, [menu, component]);
        return Items(menu);
    }

    static List<FlyoutItem> Items(FlyoutBuilder menu) =>
        (List<FlyoutItem>)typeof(FlyoutBuilder).GetField("Items", instanceMembers)!.GetValue(menu)!;

    /// <summary>The item labels, leaving out the separators.</summary>
    static IEnumerable<string> Text(List<FlyoutItem> items) =>
        items.Select(static item => item.Content.Label ?? "").Where(static text => text.Length > 0);

    /// <summary>A panel whose menus can be built without a scene behind it.</summary>
    static InspectorPanel Panel()
    {
        var assets = new AssetManager();
        var inspector = new NodeInspectorController(assets);
        var database = new AssetDatabase();
        var loader = Substitute.For<IAssetLoader>();
        var sceneTree = new SceneTreeController(assets, new SettingsService(), null!, loader,
            Substitute.For<ISceneManager>(), database);
        var undo = new UndoService(sceneTree, inspector, assets, loader);
        var operations = new PrefabOverrideOperations(sceneTree, undo, null!, database, loader);
        return new InspectorPanel(inspector, assets, new ReferencePicker(null!, null!, null!), null!, null!,
            new InspectorSettings(), null!, null!, undo, null!, operations, null!, database);
    }

    sealed class MemoryClipboard : IClipboard
    {
        public string Contents { get; set; } = string.Empty;
        public string GetClipboardText() => Contents;
        public void SetClipboardText(string text) => Contents = text;
    }

    [TypeId("c1b0f2a0-0000-4000-8000-000000000003")]
    sealed class MenuComponent : Component
    {
    }
}

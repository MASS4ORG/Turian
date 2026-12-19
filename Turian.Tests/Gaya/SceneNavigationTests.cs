namespace Turian.Tests;

/// <summary>Checks configurable held navigation and its isolation from text entry and tool shortcuts.</summary>
public sealed class SceneNavigationTests
{
    /// <summary>The vertex snap key counts only while the Scene view is focused and no text is being edited.</summary>
    [Theory]
    [InlineData(GKey.V, GayaPlugin.ViewportPanelId, false, true)]
    [InlineData(GKey.V, GayaPlugin.ViewportPanelId, true, false)]
    [InlineData(GKey.V, "another.panel", false, false)]
    [InlineData(GKey.B, GayaPlugin.ViewportPanelId, false, false)]
    public void VertexSnapKeyNeedsTheFocusedSceneView(GKey key, string panel, bool editingText, bool expected)
    {
        var shortcuts = new ShortcutService(NullLogger.Instance);
        var context = Substitute.For<IPluginContext>();
        context.Shortcuts.Returns(shortcuts);
        SceneNavigationBindings.Register(context);
        var focus = Substitute.For<IFocusTracker>();
        focus.ActivePanelId.Returns(panel);
        var input = Substitute.For<IInputHandler>();
        input.IsKeyDown(key).Returns(true);

        Assert.Equal(expected, new SceneNavigationBindings(shortcuts, focus).IsVertexSnapHeld(input, editingText));
    }

    /// <summary>Only arrows navigate by default, and focus, typing and capture suspend movement.</summary>
    [Fact]
    public void NavigationUsesArrowsAndEffectiveBindings()
    {
        var shortcuts = new ShortcutService(NullLogger.Instance);
        var context = Substitute.For<IPluginContext>();
        context.Shortcuts.Returns(shortcuts);
        SceneNavigationBindings.Register(context);
        var focus = Substitute.For<IFocusTracker>();
        focus.ActivePanelId.Returns(GayaPlugin.ViewportPanelId);
        var navigation = new SceneNavigationBindings(shortcuts, focus);
        var input = Substitute.For<IInputHandler>();
        var keys = new HashSet<GKey>();
        input.IsKeyDown(Arg.Any<GKey>()).Returns(call => keys.Contains(call.Arg<GKey>()));
        var held = new HashSet<int>();
        keys.UnionWith([GKey.W, GKey.A, GKey.S, GKey.D, GKey.Q, GKey.E]);
        navigation.Read(input, held, false);
        Assert.Empty(held);
        keys.Clear();
        keys.UnionWith([GKey.Up, GKey.Down, GKey.Left, GKey.Right]);
        navigation.Read(input, held, false);
        Assert.Equal([0, 1, 2, 3], held.Order());
        Assert.Null(shortcuts.Entries.Single(entry => entry.CommandId == SceneNavigationBindings.CommandId(4)).Effective);
        Assert.False(shortcuts.Entries.Single(entry => entry.CommandId == SceneNavigationBindings.CommandId(4)).IsModified);
        Assert.Equal("Up", navigation.DisplayFor(SceneNavigationBindings.CommandId(0)));
        Assert.Empty(shortcuts.Conflicts);
        keys.Clear();
        keys.UnionWith([GKey.Up, GKey.LeftShift]);
        navigation.Read(input, held, false);
        Assert.Equal([0], held);
        navigation.Read(input, held, true);
        Assert.Empty(held);
        focus.ActivePanelId.Returns(GayaPlugin.AssetsPanelId);
        navigation.Read(input, held, false);
        Assert.Empty(held);
        focus.ActivePanelId.Returns(GayaPlugin.ViewportPanelId);
        shortcuts.IsCapturing = true;
        navigation.Read(input, held, false);
        Assert.Empty(held);
        shortcuts.IsCapturing = false;
        shortcuts.Rebind(SceneNavigationBindings.CommandId(0), new KeyStroke(GKey.I));
        navigation.Read(input, held, false);
        Assert.Empty(held);
        keys.Add(GKey.I);
        navigation.Read(input, held, false);
        Assert.Equal([0], held);
        shortcuts.Rebind(SceneNavigationBindings.CommandId(0), KeyStroke.None);
        navigation.Read(input, held, false);
        Assert.Empty(held);
        shortcuts.Rebind(SceneNavigationBindings.CommandId(4), new KeyStroke(GKey.PageUp));
        keys.Clear();
        keys.Add(GKey.PageUp);
        navigation.Read(input, held, false);
        Assert.Equal([4], held);
        shortcuts.ResetAll();
        navigation.Read(input, held, false);
        Assert.Empty(held);
    }

    /// <summary>Held bindings honor modifiers, shadowing, chords and overrides without also dispatching a press.</summary>
    [Fact]
    public void ContinuousShortcutsHonorShortcutRules()
    {
        var shortcuts = new ShortcutService(NullLogger.Instance);
        var binding = new KeyBinding("move", GKey.Up, context: GayaPlugin.ViewportPanelId) { IsContinuous = true };
        shortcuts.Add(binding);
        var input = Substitute.For<IInputHandler>();
        var keys = new HashSet<GKey>();
        input.IsKeyDown(Arg.Any<GKey>()).Returns(call => keys.Contains(call.Arg<GKey>()));
        input.IsKeyPressed(Arg.Any<GKey>()).Returns(call => keys.Contains(call.Arg<GKey>()));
        Assert.False(Held());
        keys.Add(GKey.Up);
        Assert.True(Held());
        Assert.Null(shortcuts.Dispatch(input, GayaPlugin.ViewportPanelId));
        Assert.False(shortcuts.IsHeld("missing", input, GayaPlugin.ViewportPanelId));
        Assert.False(shortcuts.IsHeld("move", input, GayaPlugin.AssetsPanelId));
        foreach (var key in new[] { GKey.LeftControl, GKey.LeftAlt, GKey.LeftShift })
        {
            keys.Add(key);
            Assert.False(Held());
            keys.Remove(key);
        }
        keys.Add(GKey.RightShift);
        Assert.True(shortcuts.IsHeld("move", input, GayaPlugin.ViewportPanelId, KeyModifiers.Shift));
        keys.Clear();
        keys.UnionWith([GKey.RightControl, GKey.RightAlt, GKey.RightShift, GKey.Up]);
        shortcuts.Rebind("move", new KeyStroke(GKey.Up, KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Shift));
        Assert.True(Held());
        keys.Remove(GKey.RightControl);
        Assert.False(Held());
        Assert.Throws<ArgumentException>(() => shortcuts.Rebind("move", new KeyStroke(GKey.K),
            new KeyStroke(GKey.S)));
        shortcuts.ResetAll();
        keys.Clear();
        keys.Add(GKey.Up);
        shortcuts.Add(new KeyBinding("global", GKey.Up));
        Assert.Equal("move", shortcuts.Entries.First(entry => entry.CommandId == "move").CommandId);
        Assert.True(Held());
        shortcuts.Remove("move");
        Assert.False(Held());
        shortcuts.Add(binding with { Context = ShortcutContexts.Global });
        shortcuts.Add(new KeyBinding("scoped", GKey.Up, context: GayaPlugin.ViewportPanelId));
        Assert.False(Held());
        shortcuts.Remove("scoped");
        shortcuts.Remove("global");
        shortcuts.Add(new KeyBinding("chord", new KeyStroke(GKey.K), new KeyStroke(GKey.S)));
        keys.Clear();
        keys.Add(GKey.K);
        shortcuts.Dispatch(input, GayaPlugin.ViewportPanelId);
        keys.Add(GKey.Up);
        Assert.False(Held());
        shortcuts.CancelPending();
        Assert.True(Held());
        shortcuts.Remove("move");
        shortcuts.Add(binding with { Second = new KeyStroke(GKey.S) });
        Assert.False(Held());
        shortcuts.Add(binding with { Stroke = KeyStroke.None });
        Assert.False(Held());

        bool Held() => shortcuts.IsHeld("move", input, GayaPlugin.ViewportPanelId);
    }
}

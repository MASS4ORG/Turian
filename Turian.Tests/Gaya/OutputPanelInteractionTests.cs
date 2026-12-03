namespace Turian.Tests;

/// <summary>Drives Output selection, grouped severity filters and copy actions through headless frames.</summary>
[Collection(SerialTests.Name)]
public sealed class OutputPanelInteractionTests
{
    const BindingFlags instanceFields = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>Right click selects an entry and exposes open, copy-line and copy-all actions.</summary>
    [Fact]
    public void ContextMenuUsesTheClickedEvent()
    {
        LogBuffer.Clear();
        try
        {
            using var build = new BuildManager(new AppSettings(), NullLogger.Instance);
            using var services = new ServiceCollection().BuildServiceProvider();
            var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), new AssetDatabase(),
                services, NullLogger.Instance);
            var settings = new OutputPanelSettings { ClearOnRecompile = false };
            var bridge = new OutputLogBridge(settings, play, build);
            var focus = Substitute.For<IFocusTracker>();
            focus.ActivePanelId.Returns(GayaPlugin.OutputPanelId);
            var panel = new OutputPanel(NullLogger.Instance, settings, bridge, new SettingsService(),
                focus, new StudioLocalization());
            var input = Substitute.For<IInputHandler>();
            input.MousePosition.Returns(new Vector2(-1));
            var clipboard = "";
            input.GetClipboardText().Returns(_ => clipboard);
            input.When(handler => handler.SetClipboardText(Arg.Any<string>()))
                .Do(call => clipboard = call.Arg<string>());
            var gui = new Gui { Input = input };
            using var surface = SKSurface.Create(new SKImageInfo(1200, 600));
            var font = Font.FromFamilyName("sans-serif", 14);
            void Frame()
            {
                gui.Time.Update(0.016);
                InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);
                input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
                input.IsMouseButtonPressed(GMouseButton.Right).Returns(false);
                input.IsKeyPressed(GKey.Escape).Returns(false);
            }
            void Click(Vector2 at, GMouseButton button = GMouseButton.Left)
            {
                input.MousePosition.Returns(at);
                input.IsMouseButtonPressed(button).Returns(true);
                input.IsMouseButtonDown(button).Returns(true);
                Frame();
                input.IsMouseButtonDown(button).Returns(false);
                Frame();
            }
            var logger = LogBuffer.Provider.CreateLogger("Game");
            for (var i = 0; i < 2; i++)
            {
                logger.LogInformation("/missing/Game.cs(7): first\nsecond line");
            }

            logger.LogDebug("/missing/Game.cs(8): debug");
            Frame();
            var nodes = Nodes(gui.RootNode!).ToArray();
            Assert.Contains(nodes, node => node.Id == "gaya.turian.output/header/filters");
            Assert.Contains(nodes, node => node.Id == "gaya.turian.output/toggle");
            Assert.DoesNotContain(nodes, node => node.Id is "gaya.turian.output/header/scopes"
                or "gaya.turian.output/header/severity");
            var firstId = LogBuffer.Snapshot()[0].Id;
            var row = Nodes(gui.RootNode!).Single(node => node.Id == $"gaya.turian.output/row/{firstId}");
            Click(row.Center, GMouseButton.Right);
            Assert.Equal(0, typeof(OutputPanel).GetField("selectedIndex", instanceFields)!.GetValue(panel));
            var menu = new FlyoutBuilder();
            typeof(OutputPanel).GetMethod("BuildContextMenu", instanceFields)!.Invoke(panel, [menu, gui]);
            var items = (List<FlyoutItem>)typeof(FlyoutBuilder).GetField("Items", instanceFields)!.GetValue(menu)!;
            Assert.Equal(["Open", "Copy", "Copy Line", "Copy All"],
                items.Select(item => item.Content.Label));
            Assert.False(items[0].Enabled);
            items[1].Action!();
            Assert.Equal("/missing/Game.cs(7): first\nsecond line", input.GetClipboardText());
            items[2].Action!();
            Assert.Equal("/missing/Game.cs(7): first", input.GetClipboardText());
            items[3].Action!();
            Assert.Contains("second line", input.GetClipboardText());
            Assert.DoesNotContain("debug", input.GetClipboardText());
            input.IsKeyPressed(GKey.Escape).Returns(true);
            Frame();
            Frame();
            Click(row.Center);
            Click(row.Center);
            Frame();
            Assert.Equal(0, typeof(OutputPanel).GetField("selectedIndex", instanceFields)!.GetValue(panel));
            LayoutNode Part(string id) => Nodes(gui.RootNode!).Single(node => node.Id == id);
            Click(Part("gaya.turian.output/toggle/debug").Center);
            Click(Part("gaya.turian.output/toggle/information").Center);
            Frame();
            var rows = (IReadOnlyList<LogRow>)typeof(OutputPanel).GetField("rows", instanceFields)!.GetValue(panel)!;
            Assert.Equal(LogLevel.Debug, Assert.Single(rows).Line.Level);
            Click(Part("gaya.turian.output/toggle/information").Center);
            Click(Part("gaya.turian.output/header/filters").Children[0].Center);
            Frame();
            rows = (IReadOnlyList<LogRow>)typeof(OutputPanel).GetField("rows", instanceFields)!.GetValue(panel)!;
            Assert.Equal(2, rows.Count);
            Assert.Equal(2, rows[0].Count);
        }
        finally { LogBuffer.Clear(); }
    }

    /// <summary>The list limits its nodes, follows the tail on return to the bottom, and clear resets it.</summary>
    [Fact]
    public void ViewportFollowsTailAndTracksTheBuffer()
    {
        LogBuffer.Clear();
        try
        {
            using var build = new BuildManager(new AppSettings(), NullLogger.Instance);
            using var services = new ServiceCollection().BuildServiceProvider();
            var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), new AssetDatabase(),
                services, NullLogger.Instance);
            var settings = new OutputPanelSettings { ClearOnRecompile = false };
            var bridge = new OutputLogBridge(settings, play, build);
            var focus = Substitute.For<IFocusTracker>();
            focus.ActivePanelId.Returns(GayaPlugin.OutputPanelId);
            var panel = new OutputPanel(NullLogger.Instance, settings, bridge, new SettingsService(),
                focus, new StudioLocalization());
            var input = Substitute.For<IInputHandler>();
            input.MousePosition.Returns(new Vector2(-1));
            var gui = new Gui { Input = input };
            using var surface = SKSurface.Create(new SKImageInfo(1200, 600));
            var font = Font.FromFamilyName("sans-serif", 14);
            void Frame()
            {
                gui.Time.Update(0.016);
                InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);
            }

            var logger = LogBuffer.Provider.CreateLogger("Game");
            const int entryCount = 500;
            for (var index = 0; index < entryCount; index++)
            {
                logger.LogInformation("Event {Index}", index);
            }

            Frame();
            Frame();
            const string rowPrefix = "gaya.turian.output/row/";
            var nodes = Nodes(gui.RootNode!).Count(node => node.Id?.StartsWith(rowPrefix,
                StringComparison.Ordinal) == true && !node.Id[rowPrefix.Length..].Contains('/'));
            Assert.InRange(nodes, 1, entryCount / 2 - 1);
            var state = gui.GetScrollState("gaya.turian.output/log")!;
            Assert.True(state.MaxScroll.Y > 0);
            Assert.True((bool)typeof(OutputPanel).GetField("followTail", instanceFields)!.GetValue(panel)!);
            gui.ScrollToTop("gaya.turian.output/log");
            Frame();
            Frame();
            Assert.False((bool)typeof(OutputPanel).GetField("followTail", instanceFields)!.GetValue(panel)!);
            logger.LogInformation("While scrolled away");
            Frame();
            var rows = (IReadOnlyList<LogRow>)typeof(OutputPanel).GetField("rows", instanceFields)!.GetValue(panel)!;
            Assert.Equal(501, rows.Count);
            gui.ScrollToBottom("gaya.turian.output/log");
            Frame();
            Assert.True((bool)typeof(OutputPanel).GetField("followTail", instanceFields)!.GetValue(panel)!);
            logger.LogInformation("At the tail");
            Frame();
            rows = (IReadOnlyList<LogRow>)typeof(OutputPanel).GetField("rows", instanceFields)!.GetValue(panel)!;
            Assert.Equal(502, rows.Count);
            LogBuffer.Clear();
            Frame();
            rows = (IReadOnlyList<LogRow>)typeof(OutputPanel).GetField("rows", instanceFields)!.GetValue(panel)!;
            Assert.Empty(rows);
        }
        finally { LogBuffer.Clear(); }
    }

    static IEnumerable<LayoutNode> Nodes(LayoutNode node) =>
        new[] { node }.Concat(node.Children.SelectMany(Nodes));
}

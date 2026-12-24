namespace Gaya.Tests;

/// <summary>
/// Every tab lists every setting; right-clicking a row the selected scope overrides offers Revert, which removes
/// only that scope's value. These tests drive it through the real panel.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class SettingsScopeMenuTests : IDisposable
{
    const string PageId = "test.menu";

    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-scope-menu-{Guid.NewGuid():N}");

    [EditorSetting("Tools", Id = PageId)]
    sealed class ToolsPage
    {
        public string Editor { get; [UsedImplicitly] set; } = "builtin";
    }

    /// <summary>Deletes everything the test wrote.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    (WorkbenchFrame Frame, ToolsPage Page) Open()
    {
        var frame = new WorkbenchFrame();
        var shell = PluginHost.Load([], NullLogger.Instance);
        frame.Panels.Register(shell.Panels.All.Single(static panel => panel.Id == ShellPanels.Settings));
        var page = new ToolsPage();
        foreach (var other in frame.Settings.Pages.ToArray())
        {
            frame.Settings.Remove(other.Id);
        }

        frame.Settings.BindWorkspace(Path.Combine(root, "project"));
        frame.Settings.BindPersonal(Guid.NewGuid().ToString("D"));
        frame.Settings.Register(page);
        frame.Draw();
        frame.Workbench.ShowPanel(ShellPanels.Settings);
        frame.Draw();
        frame.Draw();
        return (frame, page);
    }

    static LayoutNode Node(WorkbenchFrame frame, string id) =>
        WorkbenchFrame.Descendants(frame.Gui.RootNode!).Single(node => node.Id == id);

    static void Click(WorkbenchFrame frame, Vector2 pointer, GMouseButton button = GMouseButton.Left)
    {
        frame.Input.MousePosition.Returns(pointer);
        frame.Input.IsMouseButtonPressed(button).Returns(true);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(button).Returns(false);
        frame.Draw();
        frame.Draw();
    }

    /// <summary>Reverting in one tab removes that tab's override and leaves the lower scopes' values.</summary>
    [Fact]
    public void RevertRemovesOnlyTheSelectedScopesOverride()
    {
        var (frame, page) = Open();
        using (frame)
        {
            var settings = frame.Settings;
            settings.Write(PageId, "Editor", SettingsScope.User, "global");
            settings.Write(PageId, "Editor", SettingsScope.Workspace, "shared");
            Assert.Equal("shared", page.Editor);

            Click(frame, Node(frame, "settings/scope/Workspace").Rect.Center);
            var row = Node(frame, $"settings/{PageId}/body/f0").Rect;
            var position = new Vector2(row.X + 20, row.Y + row.H / 2);
            Click(frame, position, GMouseButton.Right);
            Click(frame, position + new Vector2(14, 12));

            Assert.Equal([SettingsScope.User], settings.ScopesHolding(PageId, "Editor"));
            Assert.Equal("global", page.Editor);
        }
    }

    /// <summary>A tab whose scope holds nothing still lists the setting, which it inherits from a lower scope.</summary>
    [Fact]
    public void EveryTabListsInheritedSettings()
    {
        var (frame, _) = Open();
        using (frame)
        {
            frame.Settings.Write(PageId, "Editor", SettingsScope.User, "global");
            foreach (var tab in new[] { "User", "Workspace", "Personal" })
            {
                Click(frame, Node(frame, $"settings/scope/{tab}").Rect.Center);
                Assert.NotNull(Node(frame, $"settings/{PageId}/body/f0"));
            }
        }
    }
}

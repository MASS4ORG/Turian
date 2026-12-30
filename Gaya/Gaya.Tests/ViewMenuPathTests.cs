namespace Gaya.Tests;

/// <summary>Panel paths group View menu items without changing their layout behavior.</summary>
[Collection(SerialTests.Name)]
public sealed class ViewMenuPathTests
{
    /// <summary>Groups share their first occurrence, exclude unavailable panels and retain check toggles.</summary>
    [Fact]
    public void PathsGroupAllowedPanelsAndToggleTheirVisibility()
    {
        using var frame = new WorkbenchFrame(configure: static app =>
        {
            app.Panels.Register(new PanelDescriptor("one", "One", PanelPlacement.Left,
                static _ => new DocumentPanel("one", null))
            { ViewMenuPath = ["Workspace", "Code"] });
            app.Panels.Register(new PanelDescriptor("legacy", "Legacy", PanelPlacement.Center,
                static _ => new DocumentPanel("legacy", null)));
            app.Panels.Register(new PanelDescriptor("two", "Two", PanelPlacement.Right,
                static _ => new DocumentPanel("two", null))
            { ViewMenuPath = ["Workspace", "Code"] });
            app.Panels.Register(PanelDescriptor.ForDocuments("bound", "Bound", PanelPlacement.Bottom, ["kind"],
                static (_, document) => new DocumentPanel("bound", document)) with
            { ViewMenuPath = ["Hidden"] });
        });
        frame.Draw();

        var builder = new FlyoutBuilder();
        typeof(Workbench).GetMethod("BuildViewMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(frame.Workbench, [builder]);
        var items = (List<FlyoutItem>)typeof(FlyoutBuilder)
            .GetField("Items", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(builder)!;
        Assert.Equal("Workspace", items[0].Content.Label);
        Assert.Equal("Legacy", items[1].Content.Label);
        Assert.DoesNotContain(items, static item => item.Content.Label == "Hidden");
        var code = Assert.Single(items[0].Submenu!);
        Assert.Equal("Code", code.Content.Label);
        var children = code.Submenu!;
        Assert.Equal(["One", "Two"], children.Select(static item => item.Content.Label));

        var toggle = children[0];
        Assert.True(toggle.IsChecked!());
        toggle.OnCheckChanged!(false);
        Assert.False(toggle.IsChecked());
        toggle.OnCheckChanged(true);
        Assert.True(toggle.IsChecked());
    }
}

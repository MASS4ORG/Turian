namespace Gaya.Tests;

/// <summary>The shell host passes a panel request on to the workbench it was bound to.</summary>
[Collection(SerialTests.Name)]
public sealed class ShellHostTests
{
    /// <summary>Closing an open panel takes it out of the layout; before the window exists nothing happens.</summary>
    [Fact]
    public void ClosePanelClosesAnOpenPanelOfTheBoundWorkbench()
    {
        const string id = "gaya.test.closed";
        var drawn = 0;
        var panel = Substitute.For<IPanel>();
        panel.When(shown => shown.Render(Arg.Any<Gui>())).Do(_ => drawn++);
        using var frame = new WorkbenchFrame();
        frame.Panels.Register(new PanelDescriptor(id, "Closed", PanelPlacement.Center, _ => panel));
        var host = new ShellHost();
        host.ClosePanel(id);
        frame.Draw();
        Assert.True(drawn > 0);

        host.Bind(frame.Workbench);
        host.ClosePanel(id);
        frame.Draw();
        drawn = 0;
        frame.Draw();

        Assert.Equal(0, drawn);
    }
}

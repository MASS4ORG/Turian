namespace Gaya.Tests;

/// <summary>Checks that a panel body which throws is contained by the workbench instead of ending the frame.</summary>
[Collection(SerialTests.Name)]
public sealed class PanelBodyFailureTests
{
    sealed class ThrowingPanel : IPanel
    {
        internal int Calls;

        /// <inheritdoc />
        public void Render(Gui gui)
        {
            Calls++;
            throw new InvalidOperationException("Body failed");
        }
    }

    /// <summary>A body that throws is drawn in both passes of every frame, and never propagates out of the frame.</summary>
    [Fact]
    public void AThrowingBodyDoesNotEscapeTheFrame()
    {
        using var frame = new WorkbenchFrame();
        var panel = new ThrowingPanel();
        frame.Panels.Register(new PanelDescriptor("throws", "Throws", PanelPlacement.Center, _ => panel));

        frame.Draw();
        frame.Draw();

        Assert.Equal(4, panel.Calls);
    }
}

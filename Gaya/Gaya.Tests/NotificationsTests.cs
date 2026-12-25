namespace Gaya.Tests;

/// <summary>Messages shown from any thread become toasts over the workbench.</summary>
public sealed class NotificationsTests
{
    static IReadOnlyList<LayoutNode> Toasts(Gui gui) => gui.RootNode!.ChildNodes;

    /// <summary>A message shows once and a long one wraps.</summary>
    [Fact]
    public async Task MessagesShowAsToasts()
    {
        var notifications = new Notifications();
        var gui = new Gui { Input = Substitute.For<IInputHandler>() };
        using var surface = SKSurface.Create(new SKImageInfo(800, 600));
        var font = Font.FromFamilyName("sans-serif", 14);
        void Frame() => WorkbenchFrame.Render(gui, surface, font, notifications.Draw);

        Frame();
        Assert.Empty(Toasts(gui));

        await Task.Run(() => notifications.Show("Committed", StatusKind.Success), TestContext.Current.CancellationToken);
        notifications.Show(string.Join(' ', Enumerable.Repeat("rejected", 300)), StatusKind.Error);
        Frame();
        Frame();
        var shown = Toasts(gui).Select(static node => node.Rect).ToList();
        Assert.Equal(2, shown.Count);
        Assert.True(shown[1].H > shown[0].H * 2f);
        Assert.InRange(shown[1].W, 0f, 480f);
        Assert.Throws<ArgumentException>(() => notifications.Show(" "));
    }
}

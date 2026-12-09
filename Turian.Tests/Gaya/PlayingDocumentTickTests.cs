using Turian.Editor.Core.Play;

namespace Turian.Tests;

/// <summary>Checks that a child session's start and end reach the playing binding through the UI tick.</summary>
public sealed class PlayingDocumentTickTests
{
    /// <summary>The binding reports a child's end only when the window ticks, never from the child's exit thread.</summary>
    [Fact]
    public async Task ChildEndIsReportedOnTheTick()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var session = new StudioPlayProcessSession(null, NullLogger.Instance);
        var startInfo = new ProcessStartInfo("sh");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("sleep 30");
        var child = PlayProcessSupervisor.Start(startInfo, new PlayProcessSupervisorOptions(TimeSpan.FromMilliseconds(100)));
        typeof(StudioPlayProcessSession).GetField("process", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, child);
        typeof(StudioPlayProcessSession).GetField("playing", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, true);
        using var services = new ServiceCollection().BuildServiceProvider();
        var playMode = new PlayModeService(Substitute.For<IPlaySceneHost>(), new AssetDatabase(), services,
            NullLogger.Instance);
        using var playing = new PlayingDocument(playMode, Substitute.For<IDocumentService>(), session);
        var changes = 0;
        playing.Changed += () => changes++;

        playing.Tick();
        Assert.Equal(1, changes);
        playing.Tick();
        Assert.Equal(1, changes);

        await child.StopAsync(TestContext.Current.CancellationToken);
        Assert.False(session.IsActive);
        Assert.Equal(1, changes);

        playing.Tick();
        Assert.Equal(2, changes);
        playing.Tick();
        Assert.Equal(2, changes);
        await child.DisposeAsync();
    }
}

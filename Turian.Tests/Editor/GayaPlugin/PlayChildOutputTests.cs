using Turian.Editor.Core.Play;

namespace Turian.Tests;

/// <summary>Checks how the Studio session reports child output and child exits.</summary>
[Collection(SerialTests.Name)]
public sealed class PlayChildOutputTests
{
    /// <summary>The child's console level prefix decides the log level; unprefixed lines fall back to their stream.</summary>
    [Theory]
    [InlineData("crit: Turian.Engine[0]", PlayProcessStream.StandardError, LogLevel.Critical)]
    [InlineData("fail: Turian.Engine[0]", PlayProcessStream.StandardOutput, LogLevel.Error)]
    [InlineData("warn: Turian.Engine[0]", PlayProcessStream.StandardOutput, LogLevel.Warning)]
    [InlineData("info: Turian.Engine[0]", PlayProcessStream.StandardError, LogLevel.Information)]
    [InlineData("dbug: Turian.Engine[0]", PlayProcessStream.StandardOutput, LogLevel.Debug)]
    [InlineData("trce: Turian.Engine[0]", PlayProcessStream.StandardOutput, LogLevel.Trace)]
    [InlineData("   at Turian.Engine.Run()", PlayProcessStream.StandardError, LogLevel.Error)]
    [InlineData("plain output", PlayProcessStream.StandardOutput, LogLevel.Information)]
    public void MapsTheChildConsolePrefixToALogLevel(string line, PlayProcessStream stream, LogLevel expected) =>
        Assert.Equal(expected, StudioPlayProcessSession.ChildLogLevel(new PlayProcessOutput(stream, line)));

    /// <summary>The unexpected-exit record carries the exit code, the first 10 stderr lines and the last 40.</summary>
    [Fact]
    public async Task UnexpectedExitRecordCarriesTheFirstAndLastStderrLines()
    {
        LogBuffer.Clear();
        try
        {
            var session = new StudioPlayProcessSession(null, LogBuffer.Provider.CreateLogger("Project.Play"));
            typeof(StudioPlayProcessSession).GetField("playing", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(session, true);
            var onOutput = (Func<PlayProcessOutput, ValueTask>)Delegate.CreateDelegate(
                typeof(Func<PlayProcessOutput, ValueTask>), session, "OnOutput");
            var onExit = (Action<PlayProcessExit>)Delegate.CreateDelegate(typeof(Action<PlayProcessExit>), session, "OnExit");
            await onOutput(new PlayProcessOutput(PlayProcessStream.StandardOutput, "stdout line"));
            for (var line = 1; line <= 60; line++)
            {
                await onOutput(new PlayProcessOutput(PlayProcessStream.StandardError, $"stderr line {line:D2}"));
            }

            onExit(new PlayProcessExit(1234, 7, WasKilled: false, WasRequestedStop: false));

            var records = LogBuffer.Snapshot()
                .Where(static line => line.Category == "Project.Play"
                    && line.Text.Contains("Play child exited unexpectedly", StringComparison.Ordinal))
                .ToArray();
            var record = Assert.Single(records).Text;
            Assert.Contains("exit code 7", record, StringComparison.Ordinal);
            Assert.Contains("stderr line 01", record, StringComparison.Ordinal);
            Assert.Contains("stderr line 10", record, StringComparison.Ordinal);
            Assert.Contains("stderr line 60", record, StringComparison.Ordinal);
            Assert.Contains("stderr line 21", record, StringComparison.Ordinal);
            Assert.DoesNotContain("stderr line 15", record, StringComparison.Ordinal);
            Assert.DoesNotContain("stderr line 20", record, StringComparison.Ordinal);
            Assert.DoesNotContain("stdout line", record, StringComparison.Ordinal);
        }
        finally
        {
            LogBuffer.Clear();
        }
    }

    /// <summary>A killed child reads as inactive to the Changed handlers that report its exit.</summary>
    [Fact]
    public async Task ChildExitIsInactiveInsideChangedHandlers()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var session = new StudioPlayProcessSession(null, NullLogger.Instance);
        var onExit = (Action<PlayProcessExit>)Delegate.CreateDelegate(typeof(Action<PlayProcessExit>), session, "OnExit");
        var startInfo = new ProcessStartInfo("sh");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("sleep 30");
        var supervisor = PlayProcessSupervisor.Start(startInfo,
            new PlayProcessSupervisorOptions(TimeSpan.FromMilliseconds(100)), terminal: onExit);
        typeof(StudioPlayProcessSession).GetField("process", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, supervisor);
        typeof(StudioPlayProcessSession).GetField("playing", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, true);
        var activeInHandler = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Changed += () => activeInHandler.TrySetResult(session.IsActive);

        await supervisor.StopAsync(TestContext.Current.CancellationToken);

        Assert.False(await activeInHandler.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await supervisor.DisposeAsync();
    }
}

using Turian.Editor.Studio;

namespace Turian.Tests.Editor;

/// <summary>Checks which exits count as crashes, how often the guard restarts, and what a recovered start reports.</summary>
public sealed class StudioGuardTests
{
    /// <summary>Linux crash signals are exit codes 128 plus the signal; a clean exit, an error or an interrupt are not.</summary>
    [Theory]
    [InlineData(132)]
    [InlineData(133)]
    [InlineData(134)]
    [InlineData(135)]
    [InlineData(136)]
    [InlineData(137)]
    [InlineData(139)]
    public void FatalSignalsAreCrashesOutsideWindows(int exitCode) =>
        Assert.True(StudioGuard.IsCrashExitCode(exitCode, windows: false));

    /// <summary>Clean exits, errors, Ctrl+C and termination requests are not crashes.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(130)]
    [InlineData(131)]
    [InlineData(138)]
    [InlineData(129)]
    [InlineData(143)]
    [InlineData(-1)]
    public void OrdinaryExitsAreNotCrashesOutsideWindows(int exitCode) =>
        Assert.False(StudioGuard.IsCrashExitCode(exitCode, windows: false));

    /// <summary>On Windows a crash is a negative exit code, such as an access violation.</summary>
    [Theory]
    [InlineData(-1073741819, true)]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(132, false)]
    public void NegativeExitCodesAreCrashesOnWindows(int exitCode, bool expected) =>
        Assert.Equal(expected, StudioGuard.IsCrashExitCode(exitCode, windows: true));

    /// <summary>Three restarts within a minute are allowed, a fourth is refused.</summary>
    [Fact]
    public void ARestartIsRefusedAfterThreeWithinOneMinute()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var restarts = new List<DateTime>
        {
            now.AddSeconds(-50),
            now.AddSeconds(-30),
        };
        Assert.True(StudioGuard.MayRestart(restarts, now));

        restarts.Add(now.AddSeconds(-10));
        Assert.False(StudioGuard.MayRestart(restarts, now));
    }

    /// <summary>Restarts older than the window no longer count.</summary>
    [Fact]
    public void RestartsOutsideTheWindowDoNotCount()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var restarts = new List<DateTime>
        {
            now.AddSeconds(-61),
            now.AddSeconds(-62),
            now.AddSeconds(-90),
        };
        Assert.True(StudioGuard.MayRestart(restarts, now));
    }

    /// <summary>The guard and recovery flags come out, with the recovery file, and the other arguments keep their order.</summary>
    [Fact]
    public void GuardFlagsAreStrippedBeforeOtherParsing()
    {
        var args = StudioGuard.Strip(["--project", "x", "--guarded", "--recovered", "C:/tmp/log.log", "--scene", "y"],
            out var guarded, out var recovered);

        Assert.True(guarded);
        Assert.Equal("C:/tmp/log.log", recovered);
        Assert.Equal(["--project", "x", "--scene", "y"], args);
    }

    /// <summary>Without the flags the arguments pass through untouched.</summary>
    [Fact]
    public void ArgumentsWithoutGuardFlagsPassThrough()
    {
        var args = StudioGuard.Strip(["--project", "x"], out var guarded, out var recovered);

        Assert.False(guarded);
        Assert.Null(recovered);
        Assert.Equal(["--project", "x"], args);
    }

    /// <summary>Headless dump and script runs are never guarded.</summary>
    [Fact]
    public void HeadlessRunsAreNeverGuarded()
    {
        Assert.False(StudioGuard.ShouldGuard(["--dump", "out.png"], guarded: false));
        Assert.False(StudioGuard.ShouldGuard(["--script", "run.json"], guarded: false));
    }

    /// <summary>A run started by a guard does not guard again.</summary>
    [Fact]
    public void AGuardedChildIsNotGuardedAgain() =>
        Assert.False(StudioGuard.ShouldGuard(["--project", "x"], guarded: true));

    /// <summary>The kept lines are the first 20 and the last 40, and a short log keeps every line.</summary>
    [Fact]
    public void StderrKeepsTheFirstTwentyAndTheLastFortyLines()
    {
        var tail = new StderrTail();
        for (var i = 0; i < 100; i++)
        {
            tail.Add($"line {i}");
        }

        var lines = tail.Lines;
        Assert.Equal(60, lines.Count);
        Assert.Equal("line 0", lines[0]);
        Assert.Equal("line 19", lines[19]);
        Assert.Equal("line 60", lines[20]);
        Assert.Equal("line 99", lines[^1]);

        var brief = new StderrTail();
        for (var i = 0; i < 25; i++)
        {
            brief.Add($"line {i}");
        }

        Assert.Equal(25, brief.Lines.Count);
    }

    /// <summary>A recovered start logs one Error with the crash lines, then deletes the file.</summary>
    [Fact]
    public void ARecoveredStartLogsOneErrorAndDeletesTheReport()
    {
        var path = Path.Combine(Path.GetTempPath(), $"turian-guard-test-{Guid.NewGuid():N}.log");
        File.WriteAllLines(path, ["Unhandled exception", "   at Scripts.Hero.Update()"]);
        var factory = new CapturingLogFactory();

        StudioGuard.ReportRecovered(path, factory.CreateLogger("test"));

        var error = Assert.Single(factory.At(LogLevel.Error));
        Assert.Contains("Studio closed unexpectedly and was reopened. Project scripts are off", error);
        Assert.Contains("Assets: Recompile Scripts", error);
        Assert.Contains("Unhandled exception", error);
        Assert.Contains("at Scripts.Hero.Update()", error);
        Assert.False(File.Exists(path));
    }
}

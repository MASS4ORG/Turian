using Turian.Editor.Core.Play;

namespace Turian.Tests.Editor.Core.Play;

/// <summary>Checks output and terminal state using real child processes.</summary>
public sealed class PlayProcessSupervisorTests
{
    /// <summary>A successful child delivers output and one terminal notification.</summary>
    [Fact]
    public async Task CapturesOutputAndReportsNaturalExitOnce()
    {
        var outputChunks = new List<PlayProcessOutput>();
        var terminals = 0;
        await using var supervisor = PlayProcessSupervisor.Start(new ProcessStartInfo("dotnet", "--version"),
            output: chunk =>
            {
                lock (outputChunks)
                {
                    outputChunks.Add(chunk);
                }
                return ValueTask.CompletedTask;
            },
            terminal: _ => Interlocked.Increment(ref terminals));

        var exit = await supervisor.Completion.WaitAsync(TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken);
        Assert.Equal(supervisor.ProcessId, exit.ProcessId);
        Assert.Equal(0, exit.ExitCode);
        Assert.False(exit.WasRequestedStop);
        Assert.Equal(1, terminals);
        Assert.NotEmpty(outputChunks);
    }

    /// <summary>A nonzero child exit is reported without marking it as a requested stop.</summary>
    [Fact]
    public async Task ReportsFatalChildExitAsUnexpected()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var startInfo = new ProcessStartInfo("sh");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("exit 23");
        await using var supervisor = PlayProcessSupervisor.Start(startInfo);
        var exit = await supervisor.Completion.WaitAsync(TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.Equal(23, exit.ExitCode);
        Assert.False(exit.WasRequestedStop);
    }

    /// <summary>A terminal handler runs after the process has exited and sees IsRunning already false.</summary>
    [Fact]
    public async Task TerminalSeesProcessNotRunning()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var startInfo = new ProcessStartInfo("sh");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("sleep 30");
        var completedInTerminal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        PlayProcessSupervisor? supervisor = null;
        supervisor = PlayProcessSupervisor.Start(startInfo, new PlayProcessSupervisorOptions(TimeSpan.FromMilliseconds(100)),
            terminal: _ => completedInTerminal.TrySetResult(supervisor!.IsRunning));

        await supervisor.StopAsync(TestContext.Current.CancellationToken);

        Assert.False(await completedInTerminal.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await supervisor.DisposeAsync();
    }

    /// <summary>Output is split into whole lines per stream, with CR removed and the unterminated tail flushed.</summary>
    [Fact]
    public async Task EmitsWholeLinesPerStream()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var startInfo = new ProcessStartInfo("sh");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("printf 'one\\r\\ntwo\\nthree'; printf 'err\\n' 1>&2");
        var lines = new List<PlayProcessOutput>();
        await using var supervisor = PlayProcessSupervisor.Start(startInfo, output: chunk =>
        {
            lock (lines)
            {
                lines.Add(chunk);
            }
            return ValueTask.CompletedTask;
        });
        await supervisor.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        lock (lines)
        {
            Assert.Equal(["one", "two", "three"], lines.Where(line => line.Stream == PlayProcessStream.StandardOutput)
                .Select(line => line.Line));
            Assert.Equal(["err"], lines.Where(line => line.Stream == PlayProcessStream.StandardError)
                .Select(line => line.Line));
        }
    }

    /// <summary>A line longer than the cap is split at the cap instead of growing without bound.</summary>
    [Fact]
    public async Task SplitsLinesLongerThanTheCap()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var startInfo = new ProcessStartInfo("sh");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("printf '%5000s\\n' ''");
        var lengths = new List<int>();
        await using var supervisor = PlayProcessSupervisor.Start(startInfo, output: chunk =>
        {
            lock (lengths)
            {
                lengths.Add(chunk.Line.Length);
            }
            return ValueTask.CompletedTask;
        });
        await supervisor.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        lock (lengths)
        {
            Assert.Equal([4096, 904], lengths);
        }
    }
}

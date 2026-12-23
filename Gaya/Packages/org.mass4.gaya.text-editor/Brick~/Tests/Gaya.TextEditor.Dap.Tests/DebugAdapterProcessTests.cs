using System.Diagnostics;

namespace Gaya.TextEditor.Dap.Tests;

public sealed class DebugAdapterProcessTests
{
    static DebugAdapterLaunch Script(string windows, string posix, IReadOnlyDictionary<string, string>? environment = null) =>
        OperatingSystem.IsWindows()
            ? new DebugAdapterLaunch("powershell", ["-NoProfile", "-NonInteractive", "-Command", windows], null, environment)
            : new DebugAdapterLaunch("sh", ["-c", posix], null, environment);

    [Fact]
    public async Task TheAdaptersStreamsErrorLinesEnvironmentAndEndAreExposed()
    {
        var lines = new List<string>();
        var launch = Script(
            "[Console]::Error.WriteLine('warn ' + $env:GAYA_DAP_TEST); [Console]::Out.Write('out')",
            "echo \"warn $GAYA_DAP_TEST\" >&2; printf out",
            new Dictionary<string, string> { ["GAYA_DAP_TEST"] = "x1" });
        await using var process = DebugAdapterProcess.Start(launch, line =>
        {
            lock (lines)
            {
                lines.Add(line);
            }
        });
        using var reader = new StreamReader(process.Input);
        Assert.Equal("out", await reader.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken));
        await process.Exited.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        await Rig.Until(() =>
        {
            lock (lines)
            {
                return lines.Contains("warn x1");
            }
        }, "the error line");
    }

    [Fact]
    public async Task DisposingKillsAProcessThatWouldNotEndOnItsOwn()
    {
        var process = DebugAdapterProcess.Start(Script("Start-Sleep -Seconds 120", "sleep 120"));
        Assert.False(process.Exited.IsCompleted);
        var watch = Stopwatch.StartNew();
        await process.DisposeAsync();
        await process.Exited.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60));
        await process.DisposeAsync();
    }

    [Fact]
    public void AProgramThatDoesNotExistCannotBeStarted()
    {
        Assert.ThrowsAny<System.ComponentModel.Win32Exception>(
            static () => DebugAdapterProcess.Start(new DebugAdapterLaunch("gaya-no-such-adapter-" + Guid.NewGuid().ToString("N"), [])));
    }

    [Fact]
    public async Task ASessionRunsOverARealProcessAndSeesItEndAsACrash()
    {
        var process = DebugAdapterProcess.Start(Script("Start-Sleep -Milliseconds 300", "sleep 0.3"));
        await using var session = new DebugSession(process, new DebugSessionOptions { AdapterId = "none" });
        await Assert.ThrowsAsync<DapException>(() => session.StartAsync(TestContext.Current.CancellationToken).WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(DebugSessionState.Terminated, session.State);
        Assert.False(string.IsNullOrEmpty(session.TerminationReason));
    }
}

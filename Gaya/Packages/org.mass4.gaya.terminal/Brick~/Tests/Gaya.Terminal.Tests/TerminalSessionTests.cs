namespace Gaya.Terminal.Tests;

/// <summary>Real pseudoterminals; serial because descriptors and child processes are counted.</summary>
[Collection(SerialTests.Name)]
public sealed class TerminalSessionTests
{
    static TerminalSession Shell(string script, string? folder = null)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses /bin/sh.");
        return TerminalSession.Start(
            new ProcessLaunch("/bin/sh", ["-c", script], folder, null), 100, 10, 1000, Screens.Colors);
    }

    static string Text(TerminalSession session) => session.Snapshot().Text();

    static async Task<int> Exit(TerminalSession session)
    {
        await Eventually.Until(() => !session.IsRunning);
        return session.ExitCode!.Value;
    }

    /// <summary>The child has a controlling terminal of the right size and folder.</summary>
    [Fact]
    public async Task TheChildHasAControllingTerminalOfTheRightSizeAndFolder()
    {
        // echo ends the tty line: uutils tty before 0.12 (Ubuntu 26.04) prints no newline of its own.
        using var session = Shell(
            "echo \"$(tty)\"; stty size; echo $TERM $TERM_PROGRAM; pwd; echo ok > /dev/tty", "/usr");

        Assert.Equal(0, await Exit(session));
        await Eventually.Until(() => Text(session).EndsWith("\nok", StringComparison.Ordinal));
        var lines = Text(session).Split('\n');
        Assert.StartsWith("/dev/", lines[0], StringComparison.Ordinal);
        Assert.Equal(["10 100", "xterm-256color Gaya", "/usr", "ok"], lines[1..]);
    }

    /// <summary>Resize signals the child.</summary>
    [Fact]
    public async Task ResizeSignalsTheChild()
    {
        using var session = Shell("trap 'stty size; exit 7' WINCH; echo ready; while :; do sleep 0.05; done");
        await Eventually.Until(() => Text(session).Contains("ready", StringComparison.Ordinal));

        session.Resize(70, 12, 8, 16);

        Assert.Equal(7, await Exit(session));
        await Eventually.Until(() => Text(session).Contains("12 70", StringComparison.Ordinal));
    }

    /// <summary>Control c interrupts and input reaches the program.</summary>
    [Fact]
    public async Task ControlCInterruptsAndInputReachesTheProgram()
    {
        using var session = Shell("read line; echo got $line; exec sleep 30");
        session.SendText("abc\r");
        await Eventually.Until(() => Text(session).Contains("got abc", StringComparison.Ordinal));

        session.SendKey(TerminalKey.C, TerminalModifiers.Control);

        Assert.Equal(130, await Exit(session));
    }

    /// <summary>Terminate ends a running program and changes are coalesced.</summary>
    [Fact]
    public async Task TerminateEndsARunningProgramAndChangesAreCoalesced()
    {
        using var session = Shell("echo ready; exec sleep 30");
        var changes = 0;
        session.Changed += () => Interlocked.Increment(ref changes);
        await Eventually.Until(() => Text(session).Contains("ready", StringComparison.Ordinal));
        Assert.True(session.IsRunning);

        session.Terminate();

        Assert.Equal(129, await Exit(session));
        await Eventually.Until(() => Volatile.Read(ref changes) > 0);
        Assert.InRange(changes, 1, 10);
    }

    /// <summary>A missing program or folder is reported.</summary>
    [Fact]
    public void AMissingProgramOrFolderIsReported()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix paths.");

        var program = Assert.Throws<InvalidOperationException>(static () => TerminalSession.Start(
            new ProcessLaunch("gaya-no-such-program", [], null, null), 80, 24, 10, Screens.Colors));
        var folder = Assert.Throws<InvalidOperationException>(static () => TerminalSession.Start(
            new ProcessLaunch("/bin/sh", [], "/no/such/folder", null), 80, 24, 10, Screens.Colors));

        Assert.Contains("gaya-no-such-program", program.Message, StringComparison.Ordinal);
        Assert.Contains("/no/such/folder", folder.Message, StringComparison.Ordinal);
    }

    /// <summary>Dispose kills a program that ignores hangup.</summary>
    [Fact]
    public async Task DisposeKillsAProgramThatIgnoresHangup()
    {
        var session = Shell("trap '' HUP; echo ready; exec sleep 30");
        await Eventually.Until(() => Text(session).Contains("ready", StringComparison.Ordinal));
        var process = session.ProcessId;

        session.Dispose();
        session.Dispose();

        await Eventually.Until(() => !Directory.Exists($"/proc/{process}"));
    }

    /// <summary>Heavy output finishes and can be abandoned.</summary>
    [Fact]
    public async Task HeavyOutputFinishesAndCanBeAbandoned()
    {
        const string script = "yes | head -c 10000000; echo done";
        using (var session = Shell(script))
        {
            Assert.Equal(0, await Exit(session));
            await Eventually.Until(() => Text(session).Contains("done", StringComparison.Ordinal));
        }

        var abandoned = Shell(script);
        await Eventually.Until(() => Text(abandoned).Contains('y'));
        abandoned.Dispose();
    }

    /// <summary>Sessions leave no descriptors or zombies behind.</summary>
    [Fact]
    public async Task SessionsLeaveNoDescriptorsOrZombiesBehind()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Reads /proc.");
        var processes = new List<int>();
        for (var i = 0; i < 20; i++)
        {
            using var session = Shell(i % 2 == 0 ? "exit 0" : "exec sleep 30");
            processes.Add(session.ProcessId);
        }

        await Eventually.Until(() => processes.All(static id => !Directory.Exists($"/proc/{id}")));
        Assert.DoesNotContain(Directory.GetFiles("/proc/self/fd"), static descriptor =>
            new FileInfo(descriptor).LinkTarget?.Contains("ptmx", StringComparison.Ordinal) == true);
    }

    /// <summary>Shells are listed once per name and file.</summary>
    [Fact]
    public void ShellsAreListedOncePerNameAndFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix paths.");

        var shells = TerminalShells.FromPaths(["", "# comment", "/bin/sh", "/usr/bin/sh", "/no/shell", "/bin/false"]);

        Assert.Equal("/bin/sh", Assert.Single(shells).Launch.FileName);
        Assert.NotEmpty(TerminalShells.Find());
    }
}

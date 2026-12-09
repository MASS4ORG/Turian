using System.Runtime.InteropServices;
using Debugger = System.Diagnostics.Debugger;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

namespace Turian.Editor.Studio;

/// <summary>
/// Keeps an interactive Studio running after a crash. The guard runs Studio again as a child with the same arguments;
/// when the child dies with a crash exit code, the guard restarts it with the last stderr lines saved for the Output
/// panel, so the project comes back on its own. A crash loop ends the run instead of restarting forever.
/// </summary>
public static class StudioGuard
{
    /// <summary>The restarts allowed within <see cref="RestartWindow"/>.</summary>
    public const int MaxRestarts = 3;

    /// <summary>The span over which restarts are counted.</summary>
    public static readonly TimeSpan RestartWindow = TimeSpan.FromSeconds(60);

    /// <summary>The flag the guard adds to the child, so the child does not guard itself again.</summary>
    public const string GuardedFlag = "--guarded";

    /// <summary>The flag that names the crash report file a restarted child logs and deletes.</summary>
    public const string RecoveredFlag = "--recovered";

    /// <summary>Whether an exit code is a crash: negative on Windows, a fatal signal elsewhere.</summary>
    /// <param name="exitCode">The child's exit code.</param>
    /// <param name="windows">Whether the child ran on Windows.</param>
    public static bool IsCrashExitCode(int exitCode, bool windows) =>
        windows ? exitCode < 0 : exitCode is (>= 132 and <= 137) or 139;

    /// <summary>Whether a crash may restart the child, given when earlier restarts happened.</summary>
    /// <param name="restarts">The times of earlier restarts.</param>
    /// <param name="now">The current time.</param>
    public static bool MayRestart(IReadOnlyCollection<DateTime> restarts, DateTime now) =>
        restarts.Count(time => now - time < RestartWindow) < MaxRestarts;

    /// <summary>Whether this run should become the guard: interactive, not guarded yet, and not under a debugger.</summary>
    /// <param name="args">The arguments with the guard flags removed.</param>
    /// <param name="guarded">Whether the run was started by a guard.</param>
    public static bool ShouldGuard(string[] args, bool guarded) =>
        !guarded && !Debugger.IsAttached && args is not ["--dump" or "--script", ..];

    /// <summary>Removes the guard's own flags from the arguments, so they never reach other parsing.</summary>
    /// <param name="args">The arguments as the process received them.</param>
    /// <param name="guarded">Whether the guard flag was present.</param>
    /// <param name="recoveredFile">The crash report file a restarted child must log, or null.</param>
    public static string[] Strip(string[] args, out bool guarded, out string? recoveredFile)
    {
        guarded = false;
        recoveredFile = null;
        var rest = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == GuardedFlag)
            {
                guarded = true;
            }
            else if (args[i] == RecoveredFlag && i + 1 < args.Length)
            {
                recoveredFile = args[++i];
            }
            else
            {
                rest.Add(args[i]);
            }
        }

        return [.. rest];
    }

    /// <summary>Runs Studio as a child until it exits cleanly, restarting it after crashes.</summary>
    /// <param name="args">The arguments without the guard flags.</param>
    /// <returns>The exit code of the last child, which the guard returns.</returns>
    public static int Run(string[] args)
    {
        var restarts = new List<DateTime>();
        string? recovered = null;
        while (true)
        {
            var tail = new StderrTail();
            int code;
            using (var child = StartChild(args, recovered))
            {
                child.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is not { } line)
                    {
                        return;
                    }

                    Console.Error.WriteLine(line);
                    tail.Add(line);
                };
                child.BeginErrorReadLine();
                using var forwarder = new SignalForwarder(child.Id);
                child.WaitForExit();
                code = child.ExitCode;
            }

            if (!IsCrashExitCode(code, OperatingSystem.IsWindows()))
            {
                return code;
            }

            var now = DateTime.UtcNow;
            if (!MayRestart(restarts, now))
            {
                Console.Error.WriteLine(
                    $"Studio crashed {MaxRestarts} times in {RestartWindow.TotalSeconds:0} s; not restarting.");
                return code;
            }

            restarts.Add(now);
            recovered = WriteCrashReport(tail.Lines);
        }
    }

    /// <summary>Logs a previous crash's stderr lines as one Error, then deletes their file.</summary>
    /// <param name="path">The crash report file the guard wrote.</param>
    /// <param name="log">The logger the Output panel reads from.</param>
    public static void ReportRecovered(string path, ILogger log)
    {
        var lines = File.Exists(path) ? File.ReadAllLines(path) : [];
        log.LogError(
            "Studio closed unexpectedly and was reopened. Project scripts are off: fix the code "
            + "(or use Assets: Recompile Scripts) to load them again.\n{CrashLines}",
            string.Join(Environment.NewLine, lines));
        File.Delete(path);
    }

    static Process StartChild(string[] args, string? recovered)
    {
        var host = Environment.ProcessPath
            ?? throw new InvalidOperationException("Studio's executable path is unknown.");
        var start = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };

        // Under `dotnet X.dll` the host is dotnet, and the program is the first command-line argument.
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        }

        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.ArgumentList.Add(GuardedFlag);
        if (recovered is not null)
        {
            start.ArgumentList.Add(RecoveredFlag);
            start.ArgumentList.Add(recovered);
        }

        return Process.Start(start)
            ?? throw new InvalidOperationException("Studio could not be started again.");
    }

    static string? WriteCrashReport(IReadOnlyList<string> lines)
    {
        var path = Path.Combine(Path.GetTempPath(), $"turian-studio-crash-{Guid.NewGuid():N}.log");
        try
        {
            File.WriteAllLines(path, lines);
            return path;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

/// <summary>
/// Passes SIGTERM and SIGHUP sent to the guard on to its child, so stopping the guard stops Studio. The child then
/// exits with 128 + the signal (143 or 129), which is not a crash code, so the guard does not restart it.
/// </summary>
sealed class SignalForwarder : IDisposable
{
    readonly List<PosixSignalRegistration> registrations = [];

    public SignalForwarder(int childId)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (var (signal, number) in new[] { (PosixSignal.SIGTERM, 15), (PosixSignal.SIGHUP, 1) })
        {
            registrations.Add(PosixSignalRegistration.Create(signal, context =>
            {
                // Cancel keeps the guard alive until the child has exited and it can return that exit code.
                context.Cancel = true;
                _ = Native.Kill(childId, number);
            }));
        }
    }

    public void Dispose()
    {
        foreach (var registration in registrations)
        {
            registration.Dispose();
        }
    }
}

static partial class Native
{
    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    internal static partial int Kill(int pid, int signal);
}

/// <summary>Keeps the first 20 and the last 40 lines of a child's stderr, which is what a crash report needs.</summary>
public sealed class StderrTail
{
    const int HeadLines = 20;
    const int TailLines = 40;

    readonly List<string> head = [];
    readonly Queue<string> tail = new();

    /// <summary>The kept lines in order: the first lines, then the most recent ones.</summary>
    public IReadOnlyList<string> Lines => [.. head, .. tail];

    /// <summary>Keeps a line if it is among the first or the last lines seen so far.</summary>
    /// <param name="line">The next stderr line.</param>
    public void Add(string line)
    {
        if (head.Count < HeadLines)
        {
            head.Add(line);
            return;
        }

        tail.Enqueue(line);
        if (tail.Count > TailLines)
        {
            _ = tail.Dequeue();
        }
    }
}

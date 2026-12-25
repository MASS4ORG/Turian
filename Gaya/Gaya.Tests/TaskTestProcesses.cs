namespace Gaya.Tests;

/// <summary>Small real processes for the task tests, the same on Windows and elsewhere.</summary>
static class TaskTestProcesses
{
    /// <summary>A process that prints <paramref name="text"/> to its output and ends.</summary>
    public static ProcessLaunch Echo(string text, string? folder = null) => OperatingSystem.IsWindows()
        ? new ProcessLaunch("cmd.exe", ["/c", "echo", .. text.Split(' ')], folder, null)
        : new ProcessLaunch("sh", ["-c", $"echo '{text}'"], folder, null);

    /// <summary>A process that prints <paramref name="text"/> to its error stream and ends.</summary>
    public static ProcessLaunch EchoError(string text) => OperatingSystem.IsWindows()
        ? new ProcessLaunch("cmd.exe", ["/c", "echo", .. text.Split(' '), "1>&2"], null, null)
        : new ProcessLaunch("sh", ["-c", $"echo '{text}' >&2"], null, null);

    /// <summary>A process that ends with an exit code.</summary>
    public static ProcessLaunch Exit(int code) => OperatingSystem.IsWindows()
        ? new ProcessLaunch("cmd.exe", ["/c", "exit", code.ToString(CultureInfo.InvariantCulture)], null, null)
        : new ProcessLaunch("sh", ["-c", $"exit {code}"], null, null);

    /// <summary>A process that keeps running, through a child process, until it is stopped.</summary>
    public static ProcessLaunch Sleep() => OperatingSystem.IsWindows()
        ? new ProcessLaunch("cmd.exe", ["/c", "ping", "-n", "60", "127.0.0.1"], null, null)
        : new ProcessLaunch("sh", ["-c", "echo started; sleep 60"], null, null);

    /// <summary>A process that prints the value of an environment variable.</summary>
    public static ProcessLaunch EchoVariable(string name, string value) => OperatingSystem.IsWindows()
        ? new ProcessLaunch("cmd.exe", ["/c", "echo", $"%{name}%"], null, new Dictionary<string, string> { [name] = value })
        : new ProcessLaunch("sh", ["-c", $"echo \"${name}\""], null, new Dictionary<string, string> { [name] = value });

    /// <summary>A process that appends a line to <c>order.txt</c> in <paramref name="folder"/>, without spaces around it.</summary>
    public static ProcessLaunch Note(string folder, string text) => OperatingSystem.IsWindows()
        ? new ProcessLaunch("cmd.exe", ["/c", $"echo {text}>>order.txt"], folder, null)
        : new ProcessLaunch("sh", ["-c", $"echo {text} >> order.txt"], folder, null);

    /// <summary>The lines the <see cref="Note"/> processes wrote, oldest first; empty when none did.</summary>
    public static string[] Notes(string folder) => File.Exists(Path.Combine(folder, "order.txt"))
        ? [.. File.ReadAllLines(Path.Combine(folder, "order.txt")).Select(static line => line.Trim())]
        : [];

    /// <summary>Waits for a condition, failing the test instead of hanging.</summary>
    public static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not met in time.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A task over a launch.</summary>
    public static WorkspaceTask Define(string id, ProcessLaunch launch, WorkspaceTaskGroup group = WorkspaceTaskGroup.Other,
        bool isDefault = false) => new(id, id, group, launch, isDefault);

    /// <summary>Waits for a run to finish, failing the test instead of hanging.</summary>
    public static async Task Finished(TaskRun run) =>
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
}

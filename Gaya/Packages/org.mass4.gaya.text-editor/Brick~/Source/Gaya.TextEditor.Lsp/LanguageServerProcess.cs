using System.ComponentModel;
using System.Diagnostics;

namespace Gaya.TextEditor.Lsp;

/// <summary>A language server running as a child process with all three standard streams redirected, no window and
/// UTF-8 lines on its error stream. Disposing it kills the process and everything it started.</summary>
public sealed class LanguageServerProcess : IServerTransport
{
    static readonly TimeSpan KillWait = TimeSpan.FromSeconds(5);

    readonly Process process;
    readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int disposed;

    LanguageServerProcess(ProcessLaunch launch, Action<string> onErrorLine)
    {
        var info = new ProcessStartInfo(launch.FileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in launch.Arguments)
        {
            info.ArgumentList.Add(argument);
        }
        if (launch.WorkingDirectory is { } directory)
        {
            info.WorkingDirectory = directory;
        }
        foreach (var (name, value) in launch.Environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }
        process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.Exited += (_, _) => exited.TrySetResult();
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is { } text)
            {
                onErrorLine(text);
            }
        };
        process.Start();
        process.BeginErrorReadLine();
        Input = process.StandardOutput.BaseStream;
        Output = process.StandardInput.BaseStream;
    }

    /// <inheritdoc />
    public Stream Input { get; }

    /// <inheritdoc />
    public Stream Output { get; }

    /// <inheritdoc />
    public Task Exited => exited.Task;

    /// <summary>Starts the program of a launch and forwards each line of its error stream to
    /// <paramref name="onErrorLine"/>.</summary>
    /// <exception cref="Win32Exception">The program could not be started.</exception>
    public static LanguageServerProcess Start(ProcessLaunch launch, Action<string> onErrorLine) =>
        new(launch, onErrorLine);

    /// <summary>Kills the process tree if it still runs and waits briefly for it to end.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
            await process.WaitForExitAsync().WaitAsync(KillWait).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or TimeoutException)
        {
            // The process is gone already, or will not leave; either way there is nothing more to do to it.
        }
        exited.TrySetResult();
        process.Dispose();
    }
}

/// <summary>Starts language servers as child processes.</summary>
public sealed class ProcessTransportFactory : IServerTransportFactory
{
    /// <inheritdoc />
    public Task<IServerTransport> StartAsync(
        ProcessLaunch launch, Action<string> onErrorLine, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return Task.FromResult<IServerTransport>(LanguageServerProcess.Start(launch, onErrorLine));
    }
}

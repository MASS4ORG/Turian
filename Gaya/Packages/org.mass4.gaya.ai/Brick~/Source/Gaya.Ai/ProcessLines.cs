using System.ComponentModel;

namespace Gaya.Ai;

/// <summary>A real child process: redirected UTF-8 stdio without a BOM, no window, killed with its tree.</summary>
sealed class ProcessLines : IAgentLines
{
    const int TailLimit = 4096;
    readonly Process process;
    readonly StringBuilder tail = new();
    readonly SemaphoreSlim writing = new(1, 1);
    int disposed;

    public ProcessLines(ProcessLaunch launch)
    {
        var utf8 = new UTF8Encoding(false);
        var start = ProgramLocator.StartInfo(launch.FileName, launch.Arguments);
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = start.StandardErrorEncoding = utf8;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.WorkingDirectory = launch.WorkingDirectory ?? string.Empty;
        if (Path.GetFileNameWithoutExtension(launch.FileName).Equals("claude", StringComparison.OrdinalIgnoreCase))
        {
            RemoveClaudeVariables(start.Environment);
        }

        foreach (var (name, value) in launch.Environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        try
        {
            process = Process.Start(start) ?? throw new AgentException($"{launch.FileName} did not start.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            throw new AgentException($"{launch.FileName} did not start: {ex.Message}", ex);
        }

        process.ErrorDataReceived += (_, e) => KeepError(e.Data);
        process.BeginErrorReadLine();
    }

    public string ErrorTail
    {
        get
        {
            lock (tail)
            {
                return tail.ToString().Trim();
            }
        }
    }

    internal static void RemoveClaudeVariables(IDictionary<string, string?> environment)
    {
        foreach (var name in environment.Keys.Where(static name => name == "CLAUDECODE"
                     || name.StartsWith("CLAUDE_CODE_", StringComparison.Ordinal)).ToList())
        {
            environment.Remove(name);
        }
    }

    public async Task<string?> ReadLineAsync(CancellationToken cancellation = default)
    {
        try
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellation).ConfigureAwait(false);
            if (line is null)
            {
                // Lets the error stream arrive, so the tail explains why the program ended.
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }

            return line;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
                                       || (ex is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            return null;
        }
    }

    public async Task WriteLineAsync(string line, CancellationToken cancellation = default)
    {
        await writing.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await process.StandardInput.WriteAsync((line + "\n").AsMemory(), cancellation).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            throw new AgentException(Describe("The agent stopped listening."), ex);
        }
        finally
        {
            writing.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        try
        {
            process.Kill(entireProcessTree: true);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException
                                       or OperationCanceledException or NotSupportedException)
        {
            // It ended on its own, or cannot be ended; there is nothing left to do.
        }

        process.Dispose();
    }

    string Describe(string message) => ErrorTail is { Length: > 0 } error ? $"{message} {error}" : message;

    void KeepError(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return;
        }

        lock (tail)
        {
            tail.AppendLine(line);
            if (tail.Length > TailLimit)
            {
                tail.Remove(0, tail.Length - TailLimit);
            }
        }
    }
}

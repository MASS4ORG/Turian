using System.Diagnostics;

namespace Gaya.Ai.Api;

/// <summary>Runs one shell command with bounded output and time; stopping it ends the whole process tree.</summary>
static class ShellCommand
{
    public const int OutputLimit = 30_000;
    static readonly TimeSpan Drain = TimeSpan.FromSeconds(2);

    public static async Task<(int ExitCode, string Output)> RunAsync(string command, string folder,
        IEnumerable<string> withheld, TimeSpan limit, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(OperatingSystem.IsWindows() ? "/c" : "-c");
        start.ArgumentList.Add(command);
        foreach (var variable in withheld)
        {
            start.Environment.Remove(variable);
        }

        var output = new StringBuilder();
        using var process = Process.Start(start) ?? throw new IOException("The shell did not start.");
        process.StandardInput.Close();
        var reading = Task.WhenAll(PumpAsync(process.StandardOutput, output), PumpAsync(process.StandardError, output));
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        time.CancelAfter(limit);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(time.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            cancellation.ThrowIfCancellationRequested();
            timedOut = true;
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        // shortcut: a background child that keeps the pipe open is abandoned, not ended; use process groups if seen.
        await Task.WhenAny(reading, Task.Delay(Drain, CancellationToken.None)).ConfigureAwait(false);
        lock (output)
        {
            if (timedOut)
            {
                output.Append($"\nStopped after {limit.TotalSeconds:0} seconds.");
            }

            return (process.ExitCode, output.ToString());
        }
    }

    static async Task PumpAsync(StreamReader reader, StringBuilder output)
    {
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            lock (output)
            {
                output.Append(buffer, 0, read);
                if (output.Length > OutputLimit)
                {
                    output.Remove(0, output.Length - OutputLimit);
                }
            }
        }
    }
}

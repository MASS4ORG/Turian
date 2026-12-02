using System.Diagnostics;

namespace Mass4.BrickRelease;

/// <summary>A release tool that exited non-zero; carries the exit code and never any arguments or output.</summary>
sealed class ToolProcessException(string executable, int exitCode)
    : InvalidOperationException($"{executable} exited with code {exitCode}; no credentials or arguments are logged.")
{
    /// <summary>The child's process exit code.</summary>
    internal int ExitCode { get; } = exitCode;
}

static class ToolProcess
{
    internal static async Task<string> RunAsync(string executable, IEnumerable<string> arguments,
        CancellationToken cancellationToken, string? input = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var process = Start(executable, arguments, environment);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await CommunicateAsync(process, input, cancellationToken);
            return await ResultAsync(process, executable, output, error);
        }
        finally
        {
            await StopAndDrainAsync(process, output, error);
        }
    }

    static Process Start(string executable, IEnumerable<string> arguments, IReadOnlyDictionary<string, string>? environment)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        start.Environment.Remove("SSH_AUTH_SOCK");
        start.Environment.Remove("SSH_AGENT_PID");
        start.Environment.Remove("MASS4_BRICKS_CI_SIGNING_KEY");
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start release tool.");
    }

    static async Task CommunicateAsync(Process process, string? input, CancellationToken cancellationToken)
    {
        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken);
        }

        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Release tool timed out after 5 minutes; no credentials or arguments are logged.");
        }
    }

    static async Task<string> ResultAsync(Process process, string executable, Task<string> output, Task<string> error)
    {
        await Task.WhenAll(output, error);
        if (process.ExitCode != 0)
        {
            throw new ToolProcessException(executable, process.ExitCode);
        }

        return output.Result;
    }

    static async Task StopAndDrainAsync(Process process, Task<string> output, Task<string> error)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }

        await Task.WhenAll(output, error);
    }
}

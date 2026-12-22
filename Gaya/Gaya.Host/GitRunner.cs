using System.ComponentModel;
using System.Text;

namespace Gaya.Host;

/// <summary>The outcome of one git process.</summary>
/// <param name="ExitCode">The process's exit code; -1 when git could not be started.</param>
/// <param name="Output">Standard output, cut at the runner's limit.</param>
/// <param name="Error">Standard error as text, cut at a small limit.</param>
/// <param name="OutputTruncated">Whether standard output was longer than the limit.</param>
/// <param name="Started">False when the executable was not found or could not start.</param>
public sealed record GitResult(int ExitCode, byte[] Output, string Error, bool OutputTruncated, bool Started = true)
{
    /// <summary>Whether git ran and exited with zero.</summary>
    public bool Succeeded => Started && ExitCode == 0;

    /// <summary>Standard output decoded as UTF-8.</summary>
    public string Text => Encoding.UTF8.GetString(Output);

    /// <summary>The first thing worth telling the user: the error output, else the output, else the exit code.</summary>
    public string Message
    {
        get
        {
            var error = Error.Trim();
            return error.Length > 0 ? error : Text.Trim() is { Length: > 0 } text ? text : $"git exited with {ExitCode}";
        }
    }

    /// <summary>The result of a git that could not start.</summary>
    /// <param name="reason">Why, from the operating system.</param>
    /// <returns>A result with <see cref="Started"/> false.</returns>
    public static GitResult NotStarted(string reason) => new(-1, [], reason, false, false);
}

/// <summary>
/// Runs the <c>git</c> executable without a shell: arguments go through <see cref="ProcessStartInfo.ArgumentList"/>,
/// the output is bounded, prompts are disabled so a missing credential fails instead of hanging, and cancelling kills
/// git and everything it started. Credentials come from the user's own Git configuration.
/// </summary>
/// <param name="executable">The git program; the default is looked up on the path.</param>
public sealed class GitRunner(string executable = "git")
{
    /// <summary>The most standard output kept per run; the rest is read and dropped.</summary>
    public const int MaxOutputBytes = 8 * 1024 * 1024;

    const int MaxErrorBytes = 64 * 1024;
    static readonly string[] Prefix = ["--no-optional-locks", "-c", "core.quotepath=off", "-c", "color.ui=false"];

    /// <summary>Runs git once and waits for it.</summary>
    /// <param name="workingDirectory">The directory git starts in.</param>
    /// <param name="arguments">The arguments after <c>git</c>; each is passed as given, never parsed by a shell.</param>
    /// <param name="cancellation">Kills git and its child processes and throws <see cref="OperationCanceledException"/>.</param>
    /// <param name="input">Bytes written to standard input, or null for none.</param>
    /// <param name="maxOutput">The most standard output to keep.</param>
    /// <returns>The result; a git that cannot start is a result, not an exception.</returns>
    public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments,
        CancellationToken cancellation = default, byte[]? input = null, int maxOutput = MaxOutputBytes)
    {
        cancellation.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = Configure(workingDirectory, arguments) };
        try
        {
            process.Start();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or DirectoryNotFoundException)
        {
            return GitResult.NotStarted(error.Message);
        }

        var output = ReadAsync(process.StandardOutput.BaseStream, maxOutput);
        var errors = ReadAsync(process.StandardError.BaseStream, MaxErrorBytes);
        using var registration = cancellation.Register(static target => Kill((Process)target!), process);
        try
        {
            await WriteInputAsync(process, input, cancellation).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            await Settle(process, output, errors).ConfigureAwait(false);
            throw;
        }

        var (bytes, truncated) = await output.ConfigureAwait(false);
        var (errorBytes, _) = await errors.ConfigureAwait(false);
        return new GitResult(process.ExitCode, bytes, Encoding.UTF8.GetString(errorBytes), truncated);
    }

    ProcessStartInfo Configure(string workingDirectory, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in Prefix.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GIT_TERMINAL_PROMPT"] = "0";

        // Stash runs its own clean with a magic pathspec, which would match nothing and leave the untracked files behind.
        start.Environment["GIT_LITERAL_PATHSPECS"] = arguments is ["stash", ..] ? "0" : "1";
        start.Environment["GIT_EDITOR"] = "true";
        return start;
    }

    static async Task WriteInputAsync(Process process, byte[]? input, CancellationToken cancellation)
    {
        try
        {
            if (input is not null)
            {
                await process.StandardInput.BaseStream.WriteAsync(input, cancellation).ConfigureAwait(false);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Git stopped reading, and its exit code says why.
        }
    }

    static async Task<(byte[] Bytes, bool Truncated)> ReadAsync(Stream stream, int limit)
    {
        using var kept = new MemoryStream();
        var buffer = new byte[16 * 1024];
        var truncated = false;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                var room = limit - (int)kept.Length;
                kept.Write(buffer, 0, Math.Min(read, Math.Max(room, 0)));
                truncated |= read > room;
            }
        }
        catch (IOException)
        {
            // The pipe closed under a killed process.
        }

        return (kept.ToArray(), truncated);
    }

    static async Task Settle(Process process, Task output, Task errors)
    {
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(), output, errors).WaitAsync(TimeSpan.FromSeconds(5))
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException)
        {
            // A grandchild kept the pipes open; the caller is told about the cancellation regardless.
        }
    }

    static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException)
        {
            // The process ended between the check and the kill.
        }
    }
}

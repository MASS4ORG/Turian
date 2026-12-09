using Turian.Editor.Core.Play;

namespace Turian.Editor.Core;

/// <summary>
/// Loads a compiled user assembly in a helper process before Studio does, so a fatal error in project scripts
/// (a stack overflow, <c>Environment.FailFast</c>, an endless loop or a crash on a background thread) ends the helper
/// and Studio keeps its previous scripts.
/// </summary>
/// <param name="executablePath">The Studio executable that runs the helper as <c>--probe-code</c>.</param>
/// <param name="logger">Receives the outcome of each check.</param>
public sealed class UserCodeProbe(string executablePath, ILogger logger)
{
    const string BeginLine = "PROBE begin";
    const string EndLine = "PROBE end";
    const string ProbeDirectory = "probe";
    const string AcceptedFile = "probe-accepted.txt";
    const int MaximumAcceptedDigests = 16;
    const int StderrHeadLines = 10;
    const int StderrTailLines = 30;
    static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    // The digest of the last rejected code, so a repeated rejection is logged once; kept in memory only.
    string? lastRejectedDigest;

    /// <summary>
    /// How long the helper may print nothing before it is stopped. Silence before <c>PROBE begin</c> is an
    /// infrastructure failure and accepts the scripts; silence after it rejects them.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Checks the compiled assemblies beside <paramref name="assemblyPath"/> in a helper process.</summary>
    /// <param name="settings">The open project's build settings.</param>
    /// <param name="assemblyPath">The compiled primary assembly; every other assembly in its folder is checked with it.</param>
    /// <param name="cancellationToken">Cancels the check and stops the helper.</param>
    /// <returns>True when the scripts may be loaded into Studio.</returns>
    public async Task<bool> ProbeAsync(BuildAppSettings settings, string assemblyPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);

        var digest = DirectoryDigest(Path.GetDirectoryName(Path.GetFullPath(assemblyPath))!);
        var acceptedFile = Path.Combine(settings.CacheAbsoluteDir, AcceptedFile);
        if (ReadAccepted(acceptedFile).Contains(digest, StringComparer.Ordinal))
        {
            return true;
        }

        // The helper's own slots live here, never in the project's slots or assets.
        var probeRoot = Path.Combine(settings.CacheAbsoluteDir, ProbeDirectory);
        if (Directory.Exists(probeRoot))
        {
            Directory.Delete(probeRoot, recursive: true);
        }

        var output = new ProbeOutput();
        var stalled = false;
        await using var supervisor = PlayProcessSupervisor.Start(HelperStartInfo(settings, assemblyPath),
            output: output.OnLineAsync);
        while (!supervisor.Completion.IsCompleted)
        {
            await Task.WhenAny(supervisor.Completion, Task.Delay(PollInterval, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (output.Silence > Timeout)
            {
                stalled = true;
                await supervisor.StopAsync().ConfigureAwait(false);
                break;
            }
        }

        var exit = await supervisor.Completion.ConfigureAwait(false);
        if (!output.Began)
        {
            var reason = stalled ? $"did not start within {Timeout.TotalSeconds:0} s" : $"exited with code {exit.ExitCode}";
            logger.LogWarning("The scripts were not checked: the load check {Reason}. Loading them unchecked", reason);
            return true;
        }

        if (output.Ended)
        {
            RecordAccepted(acceptedFile, digest);
            return true;
        }

        var cause = stalled ? $"stopped after {Timeout.TotalSeconds:0} s without output" : $"exit code {exit.ExitCode}";

        // The same code is checked again on every open and retry; its full report is logged only once.
        if (digest == lastRejectedDigest)
        {
            logger.LogDebug("The scripts failed the load check again ({Cause}); the report was logged before", cause);
            return false;
        }

        lastRejectedDigest = digest;
        logger.LogError("{Message}", "The scripts failed the load check after \"" + output.LastProbeLine + "\": " + cause
            + "." + Environment.NewLine + output.StderrSummary() + Environment.NewLine
            + "Studio keeps the previous scripts. Fix the code to try again.");
        return false;
    }

    ProcessStartInfo HelperStartInfo(BuildAppSettings settings, string assemblyPath)
    {
        var start = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = settings.ProjectAbsoluteDir,
        };
        if (Path.GetFileNameWithoutExtension(executablePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Assembly.GetEntryAssembly()?.Location
                ?? throw new InvalidOperationException("Could not locate the Studio assembly for its code probe."));
        }

        start.ArgumentList.Add("--probe-code");
        start.ArgumentList.Add(settings.ProjectAbsoluteDir);
        start.ArgumentList.Add("--assembly");
        start.ArgumentList.Add(Path.GetFullPath(assemblyPath));
        return start;
    }

    void RecordAccepted(string file, string digest)
    {
        var lines = ReadAccepted(file);
        lines.Remove(digest);
        lines.Add(digest);
        if (lines.Count > MaximumAcceptedDigests)
        {
            lines.RemoveRange(0, lines.Count - MaximumAcceptedDigests);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllLines(file, lines);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not record that the scripts passed the load check");
        }
    }

    static List<string> ReadAccepted(string file)
    {
        var lines = new List<string>();
        try
        {
            if (File.Exists(file))
            {
                lines.AddRange(File.ReadAllLines(file).Select(static line => line.Trim()).Where(static line => line.Length > 0));
            }
        }
        catch (IOException)
        {
            lines.Clear();
        }

        return lines;
    }

    // Hashes every DLL the helper would load from the folder, so a cache hit means the same code.
    static string DirectoryDigest(string directory)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in Directory.EnumerateFiles(directory, "*.dll").Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            hash.AppendData(File.ReadAllBytes(path));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // Tracks what the helper printed: its PROBE progress lines and the head and tail of its stderr.
    sealed class ProbeOutput
    {
        readonly object gate = new();
        readonly List<string> stderrHead = [];
        readonly Queue<string> stderrTail = new();
        long lastLineTimestamp = Stopwatch.GetTimestamp();

        public bool Began { get; private set; }

        public bool Ended { get; private set; }

        public string LastProbeLine { get; private set; } = "(nothing)";

        public TimeSpan Silence
        {
            get { lock (gate) { return Stopwatch.GetElapsedTime(lastLineTimestamp); } }
        }

        public ValueTask OnLineAsync(PlayProcessOutput line)
        {
            lock (gate)
            {
                lastLineTimestamp = Stopwatch.GetTimestamp();
                if (line.Stream == PlayProcessStream.StandardError)
                {
                    if (stderrHead.Count < StderrHeadLines)
                    {
                        stderrHead.Add(line.Line);
                    }

                    stderrTail.Enqueue(line.Line);
                    if (stderrTail.Count > StderrTailLines)
                    {
                        _ = stderrTail.Dequeue();
                    }
                }
                else if (line.Line.StartsWith("PROBE ", StringComparison.Ordinal))
                {
                    LastProbeLine = line.Line;
                    Began |= line.Line == BeginLine;
                    Ended |= line.Line == EndLine;
                }
            }

            return ValueTask.CompletedTask;
        }

        public string StderrSummary()
        {
            lock (gate)
            {
                return $"stderr, first {StderrHeadLines} lines:{Environment.NewLine}"
                       + string.Join(Environment.NewLine, stderrHead)
                       + $"{Environment.NewLine}stderr, last {StderrTailLines} lines:{Environment.NewLine}"
                       + string.Join(Environment.NewLine, stderrTail);
            }
        }
    }
}

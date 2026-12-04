namespace Turian.Editor.Core;

/// <summary>
/// Accumulates elapsed time and call counts per named import stage and logs them as one table at the
/// end of an asset scan. Timing runs only when the <c>TURIAN_IMPORT_TIMING</c> environment variable is
/// <c>1</c> or <c>true</c>; otherwise each probe costs one static bool check.
/// </summary>
static class ImportTiming
{
    internal const string EnvironmentVariableName = "TURIAN_IMPORT_TIMING";

    static readonly object syncRoot = new();
    static readonly Dictionary<string, StageTotal> stages = new(StringComparer.Ordinal);

    static bool _enabled = IsEnabled(Environment.GetEnvironmentVariable(EnvironmentVariableName));

    [ThreadStatic]
    static Dictionary<string, int>? _threadCalls;

    /// <summary>Gets a value indicating whether probes record time.</summary>
    internal static bool Enabled => _enabled;

    /// <summary>Turns recording on or off for the process, so a test can count stage calls without the variable.</summary>
    /// <param name="value">Whether probes record.</param>
    internal static void SetEnabled(bool value) => _enabled = value;

    /// <summary>Gets the calls the current thread recorded for a stage, unaffected by other threads or resets.</summary>
    /// <param name="stage">The stage name.</param>
    /// <returns>The number of recorded calls on this thread.</returns>
    internal static int CallsOnThisThread(string stage) =>
        _threadCalls is not null && _threadCalls.TryGetValue(stage, out var calls) ? calls : 0;

    /// <summary>Starts a probe. Returns zero when timing is off.</summary>
    /// <returns>The timestamp to pass to <see cref="End"/>, or zero.</returns>
    internal static long Begin() => _enabled ? Stopwatch.GetTimestamp() : 0;

    /// <summary>Adds the time since <paramref name="start"/> to a stage. Does nothing when timing is off.</summary>
    /// <param name="stage">The stage name.</param>
    /// <param name="start">The value <see cref="Begin"/> returned.</param>
    internal static void End(string stage, long start)
    {
        if (_enabled)
        {
            Record(stage, Stopwatch.GetTimestamp() - start);
        }
    }

    /// <summary>Adds one call and its elapsed ticks to a stage.</summary>
    /// <param name="stage">The stage name.</param>
    /// <param name="ticks">The elapsed <see cref="Stopwatch"/> ticks.</param>
    internal static void Record(string stage, long ticks)
    {
        _threadCalls ??= new Dictionary<string, int>(StringComparer.Ordinal);
        _threadCalls[stage] = _threadCalls.GetValueOrDefault(stage) + 1;
        lock (syncRoot)
        {
            stages.TryGetValue(stage, out var total);
            stages[stage] = new StageTotal(total.Ticks + ticks, total.Calls + 1);
        }
    }

    /// <summary>Gets the totals recorded for a stage, or empty totals when none were recorded.</summary>
    /// <param name="stage">The stage name.</param>
    /// <returns>The accumulated ticks and call count.</returns>
    internal static StageTotal Get(string stage)
    {
        lock (syncRoot)
        {
            return stages.GetValueOrDefault(stage);
        }
    }

    /// <summary>Clears every stage. Called at the start of each scan.</summary>
    internal static void Reset()
    {
        lock (syncRoot)
        {
            stages.Clear();
        }
    }

    /// <summary>Logs the recorded stages, slowest first, as one table. Does nothing when timing is off.</summary>
    /// <param name="logger">The logger the table is written to.</param>
    internal static void LogTable(ILogger logger)
    {
        if (!_enabled)
        {
            return;
        }

        List<(string Stage, StageTotal Total)> rows;
        lock (syncRoot)
        {
            rows = [.. stages.Select(static pair => (pair.Key, pair.Value))];
        }

        rows.Sort(static (left, right) => right.Total.Ticks.CompareTo(left.Total.Ticks));
        logger.LogInformation("Import timing per stage:\n{Table}", FormatTable(rows));
    }

    /// <summary>Formats stage rows as a fixed-width table.</summary>
    /// <param name="rows">The rows, in the order they are printed.</param>
    /// <returns>The table text, one line per row, with a header line.</returns>
    internal static string FormatTable(IReadOnlyList<(string Stage, StageTotal Total)> rows)
    {
        var text = new StringBuilder();
        _ = text.AppendLine(CultureInfo.InvariantCulture,
            $"{"Stage",-24} {"Calls",8} {"Total ms",12} {"Avg ms",10}");
        foreach (var (stage, total) in rows)
        {
            var totalMs = total.Ticks * 1000.0 / Stopwatch.Frequency;
            var averageMs = total.Calls == 0 ? 0.0 : totalMs / total.Calls;
            _ = text.AppendLine(CultureInfo.InvariantCulture,
                $"{stage,-24} {total.Calls,8} {totalMs,12:F1} {averageMs,10:F1}");
        }

        return text.ToString();
    }

    /// <summary>Reads the switch value. Only <c>1</c> and <c>true</c>, ignoring case, enable timing.</summary>
    /// <param name="value">The raw environment variable value, or null when it is unset.</param>
    /// <returns>Whether timing is on.</returns>
    internal static bool IsEnabled(string? value) =>
        value is not null
        && (value.Equals("1", StringComparison.Ordinal)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>The accumulated time and call count of one stage.</summary>
    /// <param name="Ticks">The total elapsed <see cref="Stopwatch"/> ticks.</param>
    /// <param name="Calls">The number of recorded calls.</param>
    internal readonly record struct StageTotal(long Ticks, int Calls);
}

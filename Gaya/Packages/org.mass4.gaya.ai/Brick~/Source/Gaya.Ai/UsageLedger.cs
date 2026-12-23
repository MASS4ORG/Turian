namespace Gaya.Ai;

/// <summary>The days a usage report covers.</summary>
public enum UsageRange
{
    /// <summary>Today.</summary>
    Today,

    /// <summary>The last 7 days, today included.</summary>
    SevenDays,

    /// <summary>The last 30 days, today included.</summary>
    ThirtyDays,

    /// <summary>Everything.</summary>
    All,
}

/// <summary>What a usage report adds up by.</summary>
public enum UsageGroup
{
    /// <summary>By agent.</summary>
    Provider,

    /// <summary>By agent and model, as <c>provider/model</c>.</summary>
    Model,

    /// <summary>By day, as <c>yyyy-MM-dd</c>.</summary>
    Day,
}

/// <summary>One line of a usage report.</summary>
/// <param name="Key">The provider, model or day it adds up.</param>
/// <param name="Usage">The sum.</param>
public sealed record UsageSum(string Key, TokenUsage Usage);

/// <summary>Sums of tokens and cost per day, agent and model, kept in one small file.</summary>
public sealed class UsageLedger
{
    readonly string path;
    readonly TimeProvider time;
    readonly List<Row> rows = [];
    readonly bool readOnly;
    bool dirty;

    internal UsageLedger(string root, TimeProvider time)
    {
        path = Path.Combine(root, "usage.json");
        this.time = time;
        try
        {
            if (File.Exists(path))
            {
                rows = JsonSerializer.Deserialize<List<Row>>(File.ReadAllText(path)) ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // What cannot be read is left alone, not replaced by a new, empty count.
            readOnly = true;
        }
    }

    /// <summary>Adds up what was used.</summary>
    /// <param name="range">The days to cover.</param>
    /// <param name="group">What to add up by.</param>
    /// <returns>Days newest first, else the largest first.</returns>
    public IReadOnlyList<UsageSum> Query(UsageRange range, UsageGroup group)
    {
        var today = Today();
        var first = range switch
        {
            UsageRange.Today => today,
            UsageRange.SevenDays => today.AddDays(-6),
            UsageRange.ThirtyDays => today.AddDays(-29),
            _ => DateOnly.MinValue,
        };
        var sums = rows.Where(row => row.Day >= first)
            .GroupBy(row => group switch
            {
                UsageGroup.Provider => row.Provider,
                UsageGroup.Model => $"{row.Provider}/{row.Model}",
                _ => row.Day.ToString("O"),
            })
            .Select(static g => new UsageSum(g.Key, g.Aggregate(TokenUsage.None, static (sum, r) => sum + r.Usage)));
        return group == UsageGroup.Day
            ? [.. sums.OrderByDescending(static s => s.Key, StringComparer.Ordinal)]
            : [.. sums.OrderByDescending(static s => s.Usage.Total).ThenBy(static s => s.Key, StringComparer.Ordinal)];
    }

    internal void Add(string provider, string? model, TokenUsage usage)
    {
        var day = Today();
        var name = model ?? "unknown";
        var index = rows.FindIndex(row => row.Day == day && row.Provider == provider && row.Model == name);
        if (index < 0)
        {
            rows.Add(new(day, provider, name, usage));
        }
        else
        {
            rows[index] = rows[index] with { Usage = rows[index].Usage + usage };
        }

        dirty = true;
    }

    internal void Save()
    {
        if (!dirty || readOnly)
        {
            return;
        }

        try
        {
            AtomicFile.Write(path, JsonSerializer.Serialize(rows));
            dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Stays dirty, so the next save tries again.
        }
    }

    DateOnly Today() => DateOnly.FromDateTime(time.GetLocalNow().Date);

    sealed record Row(DateOnly Day, string Provider, string Model, TokenUsage Usage);
}

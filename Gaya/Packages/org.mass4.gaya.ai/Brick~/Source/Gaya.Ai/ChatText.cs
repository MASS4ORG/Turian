using System.Globalization;

namespace Gaya.Ai;

/// <summary>How the chat writes ages, token counts, money and durations.</summary>
static class ChatText
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>A short age such as <c>5 min</c>; a date after a month.</summary>
    public static string Age(DateTimeOffset then, DateTimeOffset now, Func<string, string> translate)
    {
        var age = now - then;
        return age.TotalMinutes < 1 ? translate(L("now"))
            : age.TotalHours < 1 ? string.Create(Invariant, $"{(int)age.TotalMinutes} min")
            : age.TotalDays < 1 ? string.Create(Invariant, $"{(int)age.TotalHours} h")
            : age.TotalDays < 30 ? string.Create(Invariant, $"{(int)age.TotalDays} d")
            : then.ToLocalTime().ToString("yyyy-MM-dd", Invariant);
    }

    /// <summary>A token count such as <c>950</c>, <c>12.3k</c> or <c>4.5M</c>.</summary>
    public static string Tokens(long count) => count switch
    {
        < 1_000 => count.ToString(Invariant),
        < 1_000_000 => string.Create(Invariant, $"{count / 1_000d:0.#}k"),
        _ => string.Create(Invariant, $"{count / 1_000_000d:0.##}M"),
    };

    /// <summary>A price in US dollars, with more digits below a cent.</summary>
    public static string Cost(decimal usd) =>
        usd > 0m && usd < 0.01m ? string.Create(Invariant, $"${usd:0.0000}") : string.Create(Invariant, $"${usd:0.00}");

    /// <summary>How long something took, such as <c>8 s</c> or <c>2 min 5 s</c>.</summary>
    public static string Duration(TimeSpan time) => time.TotalMinutes < 1
        ? string.Create(Invariant, $"{(int)Math.Max(0, time.TotalSeconds)} s")
        : string.Create(Invariant, $"{(int)time.TotalMinutes} min {time.Seconds} s");

    /// <summary>The dim line under an answer: duration, tokens and cost.</summary>
    public static string TurnSummary(TurnEntry turn, Func<string, string> translate)
    {
        var parts = new List<string> { Duration(turn.Duration) };
        if (turn.Usage is { } usage)
        {
            parts.Add($"{Tokens(usage.Total)} {translate(L("tokens"))}");
            if (usage.CostUsd is { } cost)
            {
                parts.Add(Cost(cost));
            }
        }

        if (turn.Outcome == TurnOutcome.Interrupted)
        {
            parts.Add(translate(L("stopped")));
        }

        return string.Join("  ·  ", parts);
    }

    /// <summary>What the user sees for a reasoning effort.</summary>
    public static string Effort(string effort, Func<string, string> translate) => effort switch
    {
        "minimal" => translate(L("Minimal")),
        "low" => translate(L("Low")),
        "medium" => translate(L("Medium")),
        "high" => translate(L("High")),
        "xhigh" => translate(L("Extra high")),
        "max" => translate(L("Max")),
        { Length: > 0 } => char.ToUpperInvariant(effort[0]) + effort[1..],
        _ => effort,
    };

    /// <summary>The first line, cut to a length.</summary>
    public static string FirstLine(string text, int length)
    {
        var line = text.AsSpan().Trim();
        var end = line.IndexOf('\n');
        line = end < 0 ? line : line[..end].TrimEnd();
        return line.Length <= length ? line.ToString() : string.Concat(line[..length], "…");
    }
}

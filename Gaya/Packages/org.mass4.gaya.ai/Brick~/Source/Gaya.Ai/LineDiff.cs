namespace Gaya.Ai;

/// <summary>What a line of a diff is.</summary>
enum DiffKind
{
    Same,
    Added,
    Removed,
    Gap,
}

/// <summary>A line of an inline diff.</summary>
readonly record struct DiffLine(DiffKind Kind, string Text);

/// <summary>The changed lines of a file edit with a little context, for display.</summary>
static class LineDiff
{
    const int Context = 2;

    // Beyond this many cells the middle is shown as all removed and all added instead of being matched.
    const long MaxCells = 4_000_000;

    public static IReadOnlyList<DiffLine> Compute(string? before, string after)
    {
        var old = Split(before);
        var next = Split(after);
        var (start, tail) = Unchanged(old, next);
        List<DiffLine> lines = [];
        lines.AddRange(old[..start].Select(static l => new DiffLine(DiffKind.Same, l)));
        Middle(old[start..^tail], next[start..^tail], lines);
        lines.AddRange(old[^tail..].Select(static l => new DiffLine(DiffKind.Same, l)));
        return Trim(lines);
    }

    // How many lines both start and end with.
    static (int Start, int Tail) Unchanged(string[] old, string[] next)
    {
        var start = 0;
        while (start < old.Length && start < next.Length && old[start] == next[start])
        {
            start++;
        }

        var tail = 0;
        while (tail < old.Length - start && tail < next.Length - start && old[^(tail + 1)] == next[^(tail + 1)])
        {
            tail++;
        }

        return (start, tail);
    }

    static string[] Split(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    // Longest common subsequence, walked from the start.
    static void Middle(string[] old, string[] next, List<DiffLine> lines)
    {
        if ((long)old.Length * next.Length > MaxCells)
        {
            lines.AddRange(old.Select(static l => new DiffLine(DiffKind.Removed, l)));
            lines.AddRange(next.Select(static l => new DiffLine(DiffKind.Added, l)));
            return;
        }

        Walk(old, next, Common(old, next), lines);
    }

    // The length of the longest common subsequence of what starts at each pair of lines.
    static int[,] Common(string[] old, string[] next)
    {
        var common = new int[old.Length + 1, next.Length + 1];
        for (var i = old.Length - 1; i >= 0; i--)
        {
            for (var j = next.Length - 1; j >= 0; j--)
            {
                common[i, j] = old[i] == next[j]
                    ? common[i + 1, j + 1] + 1
                    : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        return common;
    }

    static void Walk(string[] old, string[] next, int[,] common, List<DiffLine> lines)
    {
        var (a, b) = (0, 0);
        while (a < old.Length || b < next.Length)
        {
            if (a < old.Length && b < next.Length && old[a] == next[b])
            {
                lines.Add(new(DiffKind.Same, old[a]));
                (a, b) = (a + 1, b + 1);
            }
            else if (Removes(a, b, old.Length, next.Length, common))
            {
                lines.Add(new(DiffKind.Removed, old[a++]));
            }
            else
            {
                lines.Add(new(DiffKind.Added, next[b++]));
            }
        }
    }

    // Whether the next difference takes a line away rather than adding one.
    static bool Removes(int a, int b, int olds, int news, int[,] common) =>
        a < olds && (b == news || common[a + 1, b] >= common[a, b + 1]);

    // Which lines are a change or close to one.
    static bool[] Kept(List<DiffLine> lines)
    {
        var keep = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind != DiffKind.Same)
            {
                for (var k = Math.Max(0, i - Context); k <= Math.Min(lines.Count - 1, i + Context); k++)
                {
                    keep[k] = true;
                }
            }
        }

        return keep;
    }

    // Keeps the changes and their context; skipped runs become one gap line.
    static List<DiffLine> Trim(List<DiffLine> lines)
    {
        var keep = Kept(lines);
        List<DiffLine> result = [];
        for (var i = 0; i < lines.Count; i++)
        {
            if (keep[i])
            {
                result.Add(lines[i]);
            }
            else if (result.Count > 0 && result[^1].Kind != DiffKind.Gap && Array.IndexOf(keep, true, i) >= 0)
            {
                result.Add(new(DiffKind.Gap, "⋯"));
            }
        }

        return result;
    }
}

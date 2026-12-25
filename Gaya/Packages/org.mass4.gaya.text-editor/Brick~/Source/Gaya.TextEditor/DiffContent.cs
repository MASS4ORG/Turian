namespace Gaya.TextEditor;

/// <summary>Two versions of a text laid out as columns of the same height, so that equal lines share a row.</summary>
/// <param name="Changes">What differs.</param>
/// <param name="Before">How each line of the older version is shown.</param>
/// <param name="AfterWords">The parts that differ in a changed line of the newer version, by line.</param>
/// <param name="BeforeGaps">The empty rows of the older version, where the newer one has more lines.</param>
/// <param name="AfterGaps">The empty rows of the newer version, where the older one has more lines.</param>
/// <param name="Unchanged">The lines that hide, on both sides, when only the
/// changes and the lines around them show.</param>
sealed record DiffContent(TextChanges Changes, IReadOnlyList<LineAppearance> Before,
    IReadOnlyDictionary<int, IReadOnlyList<(int Start, int Length)>> AfterWords, IReadOnlyList<LineGap> BeforeGaps,
    IReadOnlyList<LineGap> AfterGaps, IReadOnlyList<(FoldingRange Before, FoldingRange After)> Unchanged)
{
    const int ContextLines = 3;
    const int MinHiddenLines = 3;

    /// <summary>How many lines the newer version gains.</summary>
    public int Added => Changes.Hunks.Sum(static hunk => hunk.AfterCount);

    /// <summary>How many lines the older version loses.</summary>
    public int Removed => Changes.Hunks.Sum(static hunk => hunk.BeforeCount);

    /// <summary>How a line of the older version is shown; a line outside the text shows nothing.</summary>
    public LineAppearance BeforeAt(int line) => line >= 0 && line < Before.Count ? Before[line] : default;

    /// <summary>Lays two versions out side by side.</summary>
    /// <param name="changes">What differs.</param>
    public static DiffContent Create(TextChanges changes)
    {
        var before = changes.Before.Select(static (_, index) => new LineAppearance(index + 1)).ToArray();
        var words = new Dictionary<int, IReadOnlyList<(int Start, int Length)>>();
        var beforeGaps = new List<LineGap>();
        var afterGaps = new List<LineGap>();
        var unchanged = new List<(FoldingRange Before, FoldingRange After)>();
        var (older, newer) = (0, 0);
        foreach (var hunk in changes.Hunks)
        {
            Hide(unchanged, older, newer, hunk.BeforeStart - older, isLast: false);
            Align(changes, hunk, before, words);
            (older, newer) = (hunk.BeforeStart + hunk.BeforeCount, hunk.AfterStart + hunk.AfterCount);
            AddGap(beforeGaps, older, hunk.AfterCount - hunk.BeforeCount);
            AddGap(afterGaps, newer, hunk.BeforeCount - hunk.AfterCount);
        }

        if (changes.Hunks.Count > 0)
        {
            Hide(unchanged, older, newer, before.Length - older, isLast: true);
        }

        return new DiffContent(changes, before, words, beforeGaps, afterGaps, unchanged);
    }

    // The lines of a change stand next to each other from its top, so the nth of both sides are compared.
    static void Align(TextChanges changes, DiffHunk hunk, LineAppearance[] before,
        Dictionary<int, IReadOnlyList<(int Start, int Length)>> words)
    {
        for (var i = 0; i < hunk.BeforeCount; i++)
        {
            var line = hunk.BeforeStart + i;
            var (older, newer) = i < hunk.AfterCount
                ? LineDiff.Words(changes.Before[line], changes.After[hunk.AfterStart + i]) : ([], []);
            before[line] = before[line] with { Change = LineChangeKind.Removed, Words = older };
            if (newer.Count > 0)
            {
                words[hunk.AfterStart + i] = newer;
            }
        }
    }

    static void AddGap(List<LineGap> gaps, int line, int rows)
    {
        if (rows > 0)
        {
            gaps.Add(new LineGap(line, rows));
        }
    }

    // The first line of a fold stays visible, so it is the last line of the context above it.
    static void Hide(List<(FoldingRange Before, FoldingRange After)> unchanged, int before, int after, int count,
        bool isLast)
    {
        var first = before == 0 && after == 0 ? 0 : ContextLines - 1;
        var last = isLast ? count - 1 : count - 1 - ContextLines;
        if (last - first >= MinHiddenLines)
        {
            unchanged.Add((new FoldingRange(before + first, before + last),
                new FoldingRange(after + first, after + last)));
        }
    }
}

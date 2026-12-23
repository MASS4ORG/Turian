namespace Gaya.TextEditor;

/// <summary>Lines of the older version replaced by lines of the newer one; either side may be empty.</summary>
/// <param name="BeforeStart">The first line in the older version.</param>
/// <param name="BeforeCount">How many lines the older version loses.</param>
/// <param name="AfterStart">The first line in the newer version.</param>
/// <param name="AfterCount">How many lines the newer version gains.</param>
readonly record struct DiffHunk(int BeforeStart, int BeforeCount, int AfterStart, int AfterCount);

/// <summary>Finds the smallest set of changed lines or words between two texts, with Myers' algorithm.</summary>
static class LineDiff
{
    // shortcut: memory grows with the square of the edits, so texts further apart than this show the part between
    // their first and last difference as one change; switch to the linear-space variant when that shows up.
    const int MaxLineEdits = 2_000;
    const int MaxWordEdits = 200;
    const int MaxWordLine = 2_000;

    /// <summary>The changed parts between two lists of lines, in order.</summary>
    public static IReadOnlyList<DiffHunk> Compare(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        return Compare(Number(before, ids), Number(after, ids), MaxLineEdits);
    }

    /// <summary>Splits a text into its lines; a line break at the end adds no empty line.</summary>
    public static string[] Lines(string text)
    {
        text = TextBufferText.NormalizeLineBreaks(text);
        return text.Length == 0 ? [] : (text.EndsWith('\n') ? text[..^1] : text).Split('\n');
    }

    /// <summary>
    /// The columns that differ between two versions of a line. Both are empty when the lines have too little in common
    /// for single words to help.
    /// </summary>
    public static (IReadOnlyList<(int Start, int Length)> Before, IReadOnlyList<(int Start, int Length)> After) Words(
        string before, string after)
    {
        if (before.Length > MaxWordLine || after.Length > MaxWordLine)
        {
            return ([], []);
        }

        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var (older, olderStarts) = Tokens(before, ids);
        var (newer, newerStarts) = Tokens(after, ids);
        var hunks = Compare(older, newer, MaxWordEdits);
        var olderRanges = Ranges(hunks.Select(static hunk => (hunk.BeforeStart, hunk.BeforeCount)), olderStarts);
        var newerRanges = Ranges(hunks.Select(static hunk => (hunk.AfterStart, hunk.AfterCount)), newerStarts);
        var changed = Math.Max(Visible(before, olderRanges), Visible(after, newerRanges));
        var total = Math.Max(Visible(before, [(0, before.Length)]), Visible(after, [(0, after.Length)]));
        return changed * 3 > total * 2 ? ([], []) : (olderRanges, newerRanges);
    }

    static int Visible(string text, IReadOnlyList<(int Start, int Length)> ranges) =>
        ranges.Sum(range => text.Substring(range.Start, range.Length).Count(static c => !char.IsWhiteSpace(c)));

    static int[] Number(IReadOnlyList<string> items, Dictionary<string, int> ids)
    {
        var numbers = new int[items.Count];
        for (var i = 0; i < numbers.Length; i++)
        {
            if (!ids.TryGetValue(items[i], out numbers[i]))
            {
                numbers[i] = ids[items[i]] = ids.Count;
            }
        }

        return numbers;
    }

    // Cuts a line into words, runs of white space and single other characters.
    static (int[] Tokens, List<int> Starts) Tokens(string text, Dictionary<string, int> ids)
    {
        var words = new List<string>();
        var starts = new List<int>();
        for (var i = 0; i < text.Length;)
        {
            var kind = KindOf(text[i]);
            var end = i + 1;
            while (kind != 0 && end < text.Length && KindOf(text[end]) == kind)
            {
                end++;
            }

            starts.Add(i);
            words.Add(text[i..end]);
            i = end;
        }

        starts.Add(text.Length);
        return (Number(words, ids), starts);
    }

    static int KindOf(char c) => char.IsLetterOrDigit(c) || c == '_' ? 1 : char.IsWhiteSpace(c) ? 2 : 0;

    static List<(int Start, int Length)> Ranges(IEnumerable<(int Start, int Count)> hunks, List<int> starts) =>
        [.. hunks.Where(static hunk => hunk.Count > 0)
            .Select(hunk => (starts[hunk.Start], starts[hunk.Start + hunk.Count] - starts[hunk.Start]))];

    static List<DiffHunk> Compare(int[] before, int[] after, int maxEdits)
    {
        var shorter = Math.Min(before.Length, after.Length);
        var head = 0;
        while (head < shorter && before[head] == after[head])
        {
            head++;
        }

        var tail = 0;
        while (tail < shorter - head && before[^(tail + 1)] == after[^(tail + 1)])
        {
            tail++;
        }

        var older = before.Length - head - tail;
        var newer = after.Length - head - tail;
        var hunks = new List<DiffHunk>();
        var (x, y) = (0, 0);
        foreach (var (start, other, length) in Match(before.AsSpan(head, older), after.AsSpan(head, newer), maxEdits))
        {
            Add(start, other);
            (x, y) = (start + length, other + length);
        }

        Add(older, newer);
        return hunks;

        void Add(int beforeEnd, int afterEnd)
        {
            if (beforeEnd > x || afterEnd > y)
            {
                hunks.Add(new DiffHunk(head + x, beforeEnd - x, head + y, afterEnd - y));
            }
        }
    }

    // The runs both sides share, in order; none when they are further apart than the limit.
    static List<(int Before, int After, int Length)> Match(ReadOnlySpan<int> before, ReadOnlySpan<int> after,
        int maxEdits)
    {
        if (before.IsEmpty || after.IsEmpty)
        {
            return [];
        }

        var limit = Math.Min(before.Length + after.Length, maxEdits);
        var origin = limit + 1;
        var furthest = new int[2 * limit + 3];
        var trace = new List<int[]>();
        for (var edits = 0; edits <= limit; edits++)
        {
            trace.Add(furthest[(origin - edits)..(origin + edits + 1)]);
            for (var k = -edits; k <= edits; k += 2)
            {
                var down = k == -edits || (k != edits && furthest[origin + k - 1] < furthest[origin + k + 1]);
                var x = down ? furthest[origin + k + 1] : furthest[origin + k - 1] + 1;
                while (x < before.Length && x - k < after.Length && before[x] == after[x - k])
                {
                    x++;
                }

                furthest[origin + k] = x;
                if (x >= before.Length && x - k >= after.Length)
                {
                    return Backtrack(trace, before.Length, after.Length);
                }
            }
        }

        return [];
    }

    static List<(int Before, int After, int Length)> Backtrack(List<int[]> trace, int x, int y)
    {
        var runs = new List<(int Before, int After, int Length)>();
        for (var edits = trace.Count - 1; edits > 0; edits--)
        {
            var furthest = trace[edits];
            var k = x - y;
            var down = k == -edits || (k != edits && furthest[k - 1 + edits] < furthest[k + 1 + edits]);
            var previous = down ? furthest[k + 1 + edits] : furthest[k - 1 + edits];
            var start = down ? previous : previous + 1;
            if (x > start)
            {
                runs.Add((start, start - k, x - start));
            }

            x = previous;
            y = previous - (down ? k + 1 : k - 1);
        }

        if (x > 0)
        {
            runs.Add((0, 0, x));
        }

        runs.Reverse();
        return runs;
    }
}

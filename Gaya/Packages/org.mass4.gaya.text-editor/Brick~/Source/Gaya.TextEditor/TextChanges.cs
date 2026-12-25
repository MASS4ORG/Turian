namespace Gaya.TextEditor;

/// <summary>What differs between an older version of a file and a text, and which of it is staged.</summary>
sealed record TextChanges
{
    const string LineBreak = "\n";

    readonly byte[]? before;
    readonly byte[]? staged;
    readonly TextFileContent text;

    TextChanges(byte[]? before, byte[]? staged, TextFileContent text) =>
        (this.before, this.staged, this.text) = (before, staged, text);

    /// <summary>The lines of the older version.</summary>
    public required IReadOnlyList<string> Before { get; init; }

    /// <summary>The lines of the text.</summary>
    public required IReadOnlyList<string> After { get; init; }

    /// <summary>The changes, in order.</summary>
    public required IReadOnlyList<DiffHunk> Hunks { get; init; }

    /// <summary>The changes the staging area already holds.</summary>
    public required IReadOnlySet<DiffHunk> Staged { get; init; }

    /// <summary>Whether the older version holds the file, so that a change can go back to it.</summary>
    public bool HasBefore => before is not null;

    /// <summary>Compares two versions.</summary>
    /// <param name="before">The older version's content, or null when it does not hold the file.</param>
    /// <param name="staged">The staged content, or null when nothing is staged.</param>
    /// <param name="after">The text, with the line breaks and the encoding it is saved with.</param>
    public static TextChanges Create(byte[]? before, byte[]? staged, TextFileContent after)
    {
        var older = Lines(before);
        var newer = LineDiff.Lines(after.Text);
        var hunks = LineDiff.Compare(older, newer);
        var index = Lines(staged);
        var stagedHunks = staged is null && before is not null ? [] : LineDiff.Compare(older, index);
        return new TextChanges(before, staged, after)
        {
            Before = older,
            After = newer,
            Hunks = hunks,
            Staged = hunks.Where(hunk => stagedHunks.Any(other => Same(hunk, newer, other, index))).ToHashSet(),
        };
    }

    /// <summary>The change that covers a line of the text or removed lines above it, or null.</summary>
    public DiffHunk? At(int line)
    {
        foreach (var hunk in Hunks)
        {
            if (line >= hunk.AfterStart && line < hunk.AfterStart + Math.Max(1, hunk.AfterCount))
            {
                return hunk;
            }
        }

        return null;
    }

    /// <summary>The content to stage so that the staging area holds one change more or less.</summary>
    /// <param name="hunk">One of <see cref="Hunks"/>.</param>
    /// <param name="stage">Whether to stage the change instead of taking it out.</param>
    /// <returns>The content, or null when the staging area should not hold the file.</returns>
    /// <exception cref="EncoderFallbackException">The text holds characters the
    /// file's encoding cannot write.</exception>
    public byte[]? Stage(DiffHunk hunk, bool stage)
    {
        var index = Lines(staged);
        var kept = (staged is null ? [] : LineDiff.Compare(Before, index)).Where(other => !Touches(other, hunk))
            .Select(other => (other.BeforeStart, other.BeforeCount, Lines: Slice(index, other)));
        var added = stage ? [(hunk.BeforeStart, hunk.BeforeCount, Lines: Slice(After, hunk))]
            : Array.Empty<(int BeforeStart, int BeforeCount, IEnumerable<string> Lines)>();
        var changes = kept.Concat(added).OrderBy(static change => change.BeforeStart).ToList();
        if (before is null && changes.Count == 0)
        {
            return null;
        }

        // A new file is staged the way it is saved.
        var content = before is null ? text with { Text = string.Empty } : TextFile.Decode(before);
        var lineBreak = TextBufferText.DetectLineBreak(before is null ? text.Text : content.Text);
        var takesEnd = stage && hunk.AfterCount > 0 && hunk.AfterStart + hunk.AfterCount == After.Count;
        var written = Write(content.Text, changes, lineBreak, OpenEnded(takesEnd ? text.Text : content.Text));
        return TextFile.Encode(written, content.Encoding, content.HasBom);
    }

    /// <summary>The edit that puts the older version's lines back in place of a change.</summary>
    /// <param name="buffer">The text the changes were found in.</param>
    /// <param name="hunk">One of <see cref="Hunks"/>.</param>
    public TextEdit Restore(ITextBuffer buffer, DiffHunk hunk)
    {
        if (buffer.Length == 0 && before is not null)
        {
            return new TextEdit(0, 0, TextBufferText.NormalizeLineBreaks(TextFile.Decode(before).Text));
        }

        var lines = Before.Skip(hunk.BeforeStart).Take(hunk.BeforeCount).ToList();
        var next = hunk.AfterStart + hunk.AfterCount;
        if (next < buffer.LineCount)
        {
            var from = buffer.LineStart(hunk.AfterStart);
            return new TextEdit(from, buffer.LineStart(next) - from,
                string.Concat(lines.Select(static line => line + LineBreak)));
        }

        // The change reaches the end of a text without a last line break, so the break before it goes along.
        var start = hunk.AfterStart == 0 ? 0
            : buffer.LineStart(hunk.AfterStart - 1) + buffer.LineLength(hunk.AfterStart - 1);
        return new TextEdit(start, buffer.Length - start,
            (hunk.AfterStart > 0 && lines.Count > 0 ? LineBreak : string.Empty) + string.Join(LineBreak, lines));
    }

    static string[] Lines(byte[]? content) => content is null ? [] : LineDiff.Lines(TextFile.Decode(content).Text);

    static IEnumerable<string> Slice(IReadOnlyList<string> lines, DiffHunk hunk) =>
        lines.Skip(hunk.AfterStart).Take(hunk.AfterCount);

    static bool Same(DiffHunk hunk, string[] lines, DiffHunk other, string[] otherLines) =>
        (hunk.BeforeStart, hunk.BeforeCount, hunk.AfterCount) ==
            (other.BeforeStart, other.BeforeCount, other.AfterCount)
        && Slice(lines, hunk).SequenceEqual(Slice(otherLines, other), StringComparer.Ordinal);

    // Two insertions at one place replace each other, as do changes that share a line.
    static bool Touches(DiffHunk one, DiffHunk other) => one.BeforeStart == other.BeforeStart
        || (one.BeforeStart < other.BeforeStart + other.BeforeCount
            && other.BeforeStart < one.BeforeStart + one.BeforeCount);

    // Lines that stay keep the line break they have, so a file with mixed ones changes only where it was asked to.
    static string Write(string text, List<(int BeforeStart, int BeforeCount, IEnumerable<string> Lines)> changes,
        string lineBreak, bool openEnded)
    {
        var original = SplitKeepingBreaks(text);
        var result = new List<string>();
        var next = 0;
        foreach (var (start, count, lines) in changes)
        {
            result.AddRange(original[next..start]);
            result.AddRange(lines.Select(line => line + lineBreak));
            next = start + count;
        }

        result.AddRange(original[next..]);
        for (var i = 0; i < result.Count - 1; i++)
        {
            result[i] = OpenEnded(result[i]) ? result[i] + lineBreak : result[i];
        }

        // Only a change of the last line decides whether the text ends with a line break.
        var joined = string.Concat(result);
        return openEnded && next == original.Count && joined.EndsWith(lineBreak, StringComparison.Ordinal)
            ? joined[..^lineBreak.Length] : joined;
    }

    static bool OpenEnded(string text) => text.Length > 0 && !text.EndsWith('\n') && !text.EndsWith('\r');

    static List<string> SplitKeepingBreaks(string text)
    {
        var lines = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var end = text.AsSpan(start).IndexOfAny('\r', '\n');
            var next = end < 0 ? text.Length
                : start + end + (text.AsSpan(start + end).StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1);
            lines.Add(text[start..next]);
            start = next;
        }

        return lines;
    }
}

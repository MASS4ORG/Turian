namespace Gaya.TextEditor.Tests;

public sealed class LineDiffTests
{
    static string[] Lines(string text) => [.. text.Select(static c => c.ToString())];

    static IReadOnlyList<DiffHunk> Compare(string before, string after) =>
        LineDiff.Compare(Lines(before), Lines(after));

    /// <summary>Replaces the hunks of the older text with those of the newer one.</summary>
    static string Apply(string before, string after, IReadOnlyList<DiffHunk> hunks)
    {
        var text = new StringBuilder();
        var next = 0;
        foreach (var hunk in hunks)
        {
            text.Append(before, next, hunk.BeforeStart - next).Append(after, hunk.AfterStart, hunk.AfterCount);
            next = hunk.BeforeStart + hunk.BeforeCount;
        }

        return text.Append(before, next, before.Length - next).ToString();
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("abc", "abc")]
    public void EqualTextsHaveNoChanges(string before, string after) => Assert.Empty(Compare(before, after));

    [Fact]
    public void FindsAddedRemovedAndReplacedLines()
    {
        Assert.Equal([new DiffHunk(1, 0, 1, 2)], Compare("ad", "abcd"));
        Assert.Equal([new DiffHunk(1, 2, 1, 0)], Compare("abcd", "ad"));
        Assert.Equal([new DiffHunk(1, 1, 1, 1)], Compare("abc", "axc"));
        Assert.Equal([new DiffHunk(0, 0, 0, 3)], Compare("", "abc"));
        Assert.Equal([new DiffHunk(0, 3, 0, 0)], Compare("abc", ""));
        Assert.Equal([new DiffHunk(1, 1, 1, 0), new DiffHunk(4, 0, 3, 1)], Compare("abcdef", "acdxef"));
    }

    [Fact]
    public void TheChangesAreMinimalAndTurnOneTextIntoTheOther()
    {
        var random = new Random(7);
        for (var round = 0; round < 400; round++)
        {
            var before = Text();
            var after = Text();

            var hunks = Compare(before, after);

            Assert.Equal(after, Apply(before, after, hunks));
            Assert.Equal(before.Length + after.Length - 2 * Common(before, after),
                hunks.Sum(static hunk => hunk.BeforeCount + hunk.AfterCount));
        }

        string Text() => string.Concat(Enumerable.Range(0, random.Next(0, 14))
                .Select(_ => (char)('a' + random.Next(4))));
    }

    // The length of the longest common subsequence, by the textbook table.
    static int Common(string left, string right)
    {
        var table = new int[left.Length + 1, right.Length + 1];
        for (var i = 1; i <= left.Length; i++)
        {
            for (var j = 1; j <= right.Length; j++)
            {
                table[i, j] = left[i - 1] == right[j - 1] ? table[i - 1, j - 1] + 1
                    : Math.Max(table[i - 1, j], table[i, j - 1]);
            }
        }

        return table[left.Length, right.Length];
    }

    [Fact]
    public void TextsTooFarApartShowOneChangeBetweenTheEqualEnds()
    {
        string[] before = ["top", .. Enumerable.Range(0, 1500).Select(static i => $"old {i}"), "end"];
        string[] after = ["top", .. Enumerable.Range(0, 1500).Select(static i => $"new {i}"), "end"];

        Assert.Equal([new DiffHunk(1, 1500, 1, 1500)], LineDiff.Compare(before, after));
    }

    [Fact]
    public void SplitsLinesWithoutAnEmptyOneAfterTheLastBreak()
    {
        Assert.Empty(LineDiff.Lines(""));
        Assert.Equal(["a"], LineDiff.Lines("a\r\n"));
        Assert.Equal(["a", "", "b"], LineDiff.Lines("a\r\n\nb"));
    }

    [Fact]
    public void MarksTheWordsThatDiffer()
    {
        var (before, after) = LineDiff.Words("return oldName + 1;", "return newName + 12;");

        Assert.Equal([(7, 7), (17, 1)], before);
        Assert.Equal([(7, 7), (17, 2)], after);
    }

    [Fact]
    public void MarksNoWordsWhenTheLinesHaveLittleInCommonOrAreVeryLong()
    {
        var (before, after) = LineDiff.Words("using System;", "public sealed class Widget");
        Assert.Empty(before);
        Assert.Empty(after);

        var (longer, other) = LineDiff.Words(new string('a', 3000) + " b", new string('a', 3000) + " c");
        Assert.Empty(longer);
        Assert.Empty(other);
    }
}

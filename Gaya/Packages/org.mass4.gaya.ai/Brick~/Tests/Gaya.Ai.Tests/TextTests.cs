namespace Gaya.Ai.Tests;

/// <summary>Tests of the text helpers of the chat panel.</summary>
public sealed class TextTests
{
    /// <summary>Marks added, removed and kept lines.</summary>
    [Fact]
    public void DiffsLines()
    {
        var lines = LineDiff.Compute("a\nb\nc\n", "a\nB\nc\n");

        Assert.Equal([DiffKind.Same, DiffKind.Removed, DiffKind.Added, DiffKind.Same],
            lines.Select(static l => l.Kind));
        Assert.All(LineDiff.Compute(null, "x\ny"), static l => Assert.Equal(DiffKind.Added, l.Kind));
        var far = string.Join('\n', Enumerable.Range(0, 20));
        Assert.Contains(LineDiff.Compute(far, "x" + far[1..] + "x"),
            static l => l.Kind == DiffKind.Gap);
    }

    /// <summary>Splits code blocks out and links only paths that are files.</summary>
    [Fact]
    public void SplitsAnswers()
    {
        var parts = AnswerParts.Split("see `a.cs:3` and `nope`\n```cs\nvar x;\n```\nend", static p => p == "a.cs:3");

        Assert.Equal([false, true, false], parts.Select(static p => p.IsCode));
        Assert.Contains("](", parts[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("[`nope`]", parts[0].Text, StringComparison.Ordinal);
        Assert.Equal("cs", parts[1].Language);
        Assert.Equal("var x;", parts[1].Text.TrimEnd());
    }

    /// <summary>Formats numbers and ages.</summary>
    [Fact]
    public void FormatsNumbers()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        static string Same(string text) => text;

        Assert.NotEqual(ChatText.Age(now, now, Same), ChatText.Age(now.AddDays(-3), now, Same));
        Assert.NotEmpty(ChatText.Age(now.AddMinutes(-5), now, Same));
        Assert.NotEmpty(ChatText.Age(now.AddHours(-5), now, Same));
        Assert.NotEqual(ChatText.Tokens(12), ChatText.Tokens(12_000_000));
        Assert.Equal("ab…", ChatText.FirstLine("abcd\nmore", 2));
        Assert.NotEmpty(ChatText.Cost(0.001m));
        Assert.NotEmpty(ChatText.Duration(TimeSpan.FromMinutes(3)));
    }

    /// <summary>Completes the last word that starts with an at sign, best names first.</summary>
    [Fact]
    public void CompletesFileTokens()
    {
        Assert.Equal("Ab", FileCompletion.Token("look at @Ab"));
        Assert.Null(FileCompletion.Token("mail a@b"));
        Assert.Null(FileCompletion.Token("@a then"));
        Assert.Equal(["/w/Ab.cs", "/w/x/cAb.cs"],
            FileCompletion.Rank(["/w/x/cAb.cs", "/w/Ab.cs", "/w/z.cs"], "/w", "ab"));
    }
}

namespace Gaya.TextEditor.Lsp.Tests;

public sealed class LspPositionsTests
{
    public static TheoryData<string, int, int, int> Positions => new()
    {
        { "", 0, 0, 0 },
        { "abc", 0, 0, 0 },
        { "abc", 3, 0, 3 },
        { "abc\n", 3, 0, 3 },
        { "abc\n", 4, 1, 0 },
        { "abc\ndef", 5, 1, 1 },
        { "a\n\nb", 2, 1, 0 },
        { "a\n\nb", 3, 2, 0 },
        { "a😀b", 1, 0, 1 },
        { "a😀b", 3, 0, 3 },
        { "a😀b", 4, 0, 4 },
    };

    [Theory]
    [MemberData(nameof(Positions))]
    public void AnOffsetHasItsLineAndUtf16Character(string text, int offset, int line, int character)
    {
        foreach (var buffer in Buffers(text))
        {
            Assert.Equal(new LspPosition(line, character), LspPositions.ToPosition(buffer, offset));
            Assert.Equal(offset, LspPositions.ToOffset(buffer, new LspPosition(line, character)));
        }
    }

    [Fact]
    public void AnOffsetOutsideTheTextIsClamped()
    {
        var buffer = new StringTextBuffer("ab\ncd");
        Assert.Equal(new LspPosition(0, 0), LspPositions.ToPosition(buffer, -5));
        Assert.Equal(new LspPosition(1, 2), LspPositions.ToPosition(buffer, 99));
    }

    [Fact]
    public void ACharacterPastTheLineEndIsTheEndOfTheLineContent()
    {
        var buffer = new StringTextBuffer("ab\ncd");
        Assert.Equal(2, LspPositions.ToOffset(buffer, new LspPosition(0, 50)));
        Assert.Equal(3, LspPositions.ToOffset(buffer, new LspPosition(1, -1)));
    }

    [Fact]
    public void ALinePastTheEndIsTheEndOfTheText()
    {
        var buffer = new StringTextBuffer("ab\ncd");
        Assert.Equal(5, LspPositions.ToOffset(buffer, new LspPosition(7, 0)));
        Assert.Equal(0, LspPositions.ToOffset(buffer, new LspPosition(-1, 4)));
    }

    [Fact]
    public void ALastLineWithoutANewlineEndsAtTheTextLength()
    {
        var buffer = new StringTextBuffer("one\ntwo");
        Assert.Equal(7, LspPositions.ToOffset(buffer, new LspPosition(1, 3)));
        Assert.Equal(new LspPosition(1, 3), LspPositions.ToPosition(buffer, 7));
    }

    [Fact]
    public void ARangeGivenBackwardsIsOrdered()
    {
        var buffer = new StringTextBuffer("abc\ndef");
        var range = new LspRange(new LspPosition(1, 2), new LspPosition(0, 1));
        Assert.Equal((1, 6), LspPositions.ToOffsets(buffer, range));
    }

    [Theory]
    [InlineData(0, 0, 0, 3, true)]
    [InlineData(0, 0, 1, 3, true)]
    [InlineData(0, 4, 0, 5, false)]
    [InlineData(2, 0, 2, 1, false)]
    [InlineData(-1, 0, 0, 1, false)]
    [InlineData(0, 0, 1, 4, false)]
    public void ARangeFitsOnlyWhenBothEndsAreInsideTheText(int startLine, int startCharacter, int endLine,
        int endCharacter, bool fits)
    {
        var buffer = new StringTextBuffer("abc\ndef");
        var range = new LspRange(new LspPosition(startLine, startCharacter), new LspPosition(endLine, endCharacter));
        Assert.Equal(fits, LspPositions.Fits(buffer, range));
    }

    static IEnumerable<ITextBuffer> Buffers(string text) => [new StringTextBuffer(text), new SumTreeTextBuffer(text)];
}

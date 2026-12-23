namespace Gaya.TextEditor.Protocol.Tests;

public sealed class PositionEncodingTests
{
    [Fact]
    public void LineStartsFollowEveryKindOfLineBreak()
    {
        Assert.Equal([0], PositionEncoding.LineStarts(string.Empty));
        Assert.Equal([0, 2, 5], PositionEncoding.LineStarts("a\nbc\nd"));
        Assert.Equal([0, 3, 6], PositionEncoding.LineStarts("a\r\nb\r\nc"));
        Assert.Equal([0, 2, 4], PositionEncoding.LineStarts("a\rb\rc"));
        Assert.Equal([0, 2, 3, 5], PositionEncoding.LineStarts("a\n\n\r\nx"));
        Assert.Equal([0, 3], PositionEncoding.LineStarts("a\r\n"));
        Assert.Equal([0, 2], PositionEncoding.LineStarts("a\r"));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1, 1)]
    [InlineData(0, 99, 1)]
    [InlineData(1, 0, 3)]
    [InlineData(1, 2, 5)]
    [InlineData(1, 99, 5)]
    [InlineData(2, 0, 7)]
    [InlineData(2, 1, 8)]
    [InlineData(3, 0, 8)]
    [InlineData(99, 0, 8)]
    [InlineData(-1, -1, 0)]
    public void APositionIsClampedToItsLinesContentInWindowsText(int line, int character, int expected)
    {
        // "a\r\nbc\r\nd": the line breaks are not part of a line's length.
        const string Text = "a\r\nbc\r\nd";
        Assert.Equal(expected, PositionEncoding.ToOffset(Text, new LspPosition(line, character)));
    }

    [Fact]
    public void ALoneCarriageReturnEndsALineToo()
    {
        const string Text = "ab\rcd\ref";
        Assert.Equal(3, PositionEncoding.ToOffset(Text, new LspPosition(1, 0)));
        Assert.Equal(2, PositionEncoding.ToOffset(Text, new LspPosition(0, 50)));
        Assert.Equal(new LspPosition(2, 1), PositionEncoding.ToPosition(Text, 7));
    }

    [Fact]
    public void SurrogatePairsCountAsTwoCharacters()
    {
        const string Text = "a😀b\n😀😀c";
        Assert.Equal(3, PositionEncoding.ToOffset(Text, new LspPosition(0, 3)));
        Assert.Equal(new LspPosition(0, 4), PositionEncoding.ToPosition(Text, 4));
        var starts = PositionEncoding.LineStarts(Text);
        Assert.Equal(5, starts[1]);
        Assert.Equal(9, PositionEncoding.ToOffset(Text, starts, new LspPosition(1, 4)));
        Assert.Equal(new LspPosition(1, 5), PositionEncoding.ToPosition(Text, starts, 10));
    }

    [Fact]
    public void AnOffsetConvertsBackToItsPosition()
    {
        const string Text = "one\r\ntwo\r\nthree";
        var starts = PositionEncoding.LineStarts(Text);
        for (var offset = 0; offset <= Text.Length; offset++)
        {
            var position = PositionEncoding.ToPosition(Text, starts, offset);
            var back = PositionEncoding.ToOffset(Text, starts, position);
            if (offset is not (4 or 9))
            {
                Assert.Equal(offset, back);
            }
        }
    }

    [Fact]
    public void AnOffsetInsideALineBreakIsTheEndOfTheLineAndOffsetsAreClamped()
    {
        const string Text = "ab\r\ncd";
        Assert.Equal(new LspPosition(0, 2), PositionEncoding.ToPosition(Text, 3));
        Assert.Equal(new LspPosition(1, 0), PositionEncoding.ToPosition(Text, 4));
        Assert.Equal(new LspPosition(0, 0), PositionEncoding.ToPosition(Text, -5));
        Assert.Equal(new LspPosition(1, 2), PositionEncoding.ToPosition(Text, 500));
        Assert.Equal(new LspPosition(0, 0), PositionEncoding.ToPosition(string.Empty, 0));
    }

    [Fact]
    public void ARangeConvertsToOrderedOffsets()
    {
        const string Text = "abc\ndef";
        var starts = PositionEncoding.LineStarts(Text);
        var range = new LspRange(new LspPosition(1, 2), new LspPosition(0, 1));
        Assert.Equal((1, 6), PositionEncoding.ToOffsets(Text, starts, range));
        Assert.Equal((1, 6), PositionEncoding.ToOffsets(Text, starts, new LspRange(range.End, range.Start)));
    }
}

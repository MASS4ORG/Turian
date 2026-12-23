namespace Gaya.Tests;

/// <summary>Terminal escapes become plain text with styled spans.</summary>
public sealed class AnsiParserTests
{
    static readonly ConsoleInk Red = ConsoleInk.Palette(1);

    /// <summary>Colour, cursor and title escapes are removed and plain text is kept, truncated ones included.</summary>
    [Theory]
    [InlineData("\u001b[31mred\u001b[0m text", "red text")]
    [InlineData("\u001b[1;32mOK\u001b[m", "OK")]
    [InlineData("\u001b[2K\u001b[1Gloading", "loading")]
    [InlineData("\u001b]0;title\u0007after", "after")]
    [InlineData("\u001b]8;;http://x\u001b\\link\u001b]8;;\u001b\\", "link")]
    [InlineData("\u001b(Bplain\u001bM", "plain")]
    [InlineData("cut\u001b[3", "cut")]
    [InlineData("cut\u001b", "cut")]
    [InlineData("cut\u001b]0;never", "cut")]
    [InlineData("a\u0007b", "ab")]
    [InlineData("", "")]
    public void EscapesAreStripped(string raw, string expected) =>
        Assert.Equal(expected, new AnsiParser().Parse(raw).Text);

    /// <summary>A carriage return rewinds the line, and tabs reach the next multiple of eight.</summary>
    [Fact]
    public void CarriageReturnsAndTabsShapeTheLine()
    {
        var parser = new AnsiParser();

        Assert.Equal("done 100%", parser.Parse("done  10%\rdone 100%").Text);
        Assert.Equal("text", parser.Parse("text\r").Text);
        Assert.Equal("ab      c       d", parser.Parse("ab\tc\td").Text);
        Assert.Throws<ArgumentNullException>(() => parser.Parse(null!));
    }

    /// <summary>A color stays on over the following lines until the program resets it.</summary>
    [Fact]
    public void StateCarriesOverLinesUntilReset()
    {
        var parser = new AnsiParser();

        Assert.Equal([new ConsoleSpan(1, 1, Red, default, ConsoleStyle.None)], parser.Parse("a\u001b[31mb").Spans);
        Assert.Equal([new ConsoleSpan(0, 1, Red, default, ConsoleStyle.None)], parser.Parse("c\u001b[0md").Spans);
        Assert.Empty(parser.Parse("e").Spans);
    }

    /// <summary>The 16, 256 and direct color forms, with semicolons or colons.</summary>
    [Fact]
    public void ColorsAreRead()
    {
        static ConsoleSpan One(string codes) => Assert.Single(new AnsiParser().Parse($"\u001b[{codes}mx").Spans);

        Assert.Equal(ConsoleInk.Palette(9), One("91").Foreground);
        Assert.Equal(ConsoleInk.Palette(12), One("104").Background);
        Assert.Equal(ConsoleInk.Palette(2), One("42").Background);
        Assert.Equal(ConsoleInk.Palette(200), One("38;5;200").Foreground);
        Assert.Equal(ConsoleInk.Palette(200), One("48:5:200").Background);
        Assert.Equal(ConsoleInk.Rgb(1, 2, 3), One("38;2;1;2;3").Foreground);
        Assert.Equal(ConsoleInk.Rgb(1, 2, 3), One("38:2:1:2:3").Foreground);
        Assert.Equal(ConsoleInk.Rgb(1, 2, 3), One("38:2::1:2:3").Foreground);
        Assert.Equal(ConsoleStyle.Bold, One("38;5;1;1").Style);
        Assert.Empty(new AnsiParser().Parse("\u001b[38;5mx\u001b[?1mx").Spans);
    }

    /// <summary>Attributes switch on and off one by one; inverse is a flag for the painter.</summary>
    [Fact]
    public void StylesAreRead()
    {
        var parser = new AnsiParser();
        var all = ConsoleStyle.Bold | ConsoleStyle.Faint | ConsoleStyle.Italic | ConsoleStyle.Underline
            | ConsoleStyle.Inverse | ConsoleStyle.Strikethrough;

        Assert.Equal(all, Assert.Single(parser.Parse("\u001b[1;2;3;4;7;9mx").Spans).Style);
        Assert.Empty(parser.Parse("\u001b[22;23;24;27;29;39;49mx").Spans);
        Assert.Empty(parser.Parse("\u001b[4m\u001b[4:0mx").Spans);
    }

    /// <summary>Palette colors follow the theme's terminal colors, and the rest follow the xterm table.</summary>
    [Fact]
    public void PaletteResolvesColors()
    {
        var fallback = GuiColor.FromArgb(255, 9, 9, 9);

        Assert.Equal(fallback, ConsolePalette.Resolve(default, fallback));
        Assert.Equal(GuiColor.FromArgb(255, 1, 2, 3), ConsolePalette.Resolve(ConsoleInk.Rgb(1, 2, 3), fallback));
        Assert.Equal(GuiColor.FromArgb(255, 255, 0, 0), ConsolePalette.Resolve(ConsoleInk.Palette(196), fallback));
        Assert.Equal(GuiColor.FromArgb(255, 8, 8, 8), ConsolePalette.Resolve(ConsoleInk.Palette(232), fallback));
        Assert.NotEqual(fallback, ConsolePalette.Resolve(ConsoleInk.Palette(1), fallback));
    }
}

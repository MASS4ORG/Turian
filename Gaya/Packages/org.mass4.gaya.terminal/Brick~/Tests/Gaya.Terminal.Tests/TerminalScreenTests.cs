namespace Gaya.Terminal.Tests;

/// <summary>What the screen reports and encodes, without a child process.</summary>
public sealed class TerminalScreenTests
{
    /// <summary>Snapshot merges equal cells into colored runs.</summary>
    [Fact]
    public void SnapshotMergesEqualCellsIntoColoredRuns()
    {
        using var screen = Screens.Create(writes: "ab\e[1;31mcd\e[0m ef");

        var row = screen.Snapshot().Rows[0];

        Assert.Equal("abcd ef", row.Text);
        Assert.Equal(3, row.Runs.Length);
        Assert.Equal(("cd", 2, 2), (row.Runs[1].Text, row.Runs[1].Column, row.Runs[1].Columns));
        Assert.Equal(Screens.Colors.Palette[1], row.Runs[1].Foreground);
        Assert.Equal(TerminalStyle.Bold, row.Runs[1].Style);
        Assert.Null(row.Runs[0].Foreground);
    }

    /// <summary>Theme change recolors palette text.</summary>
    [Fact]
    public void ThemeChangeRecolorsPaletteText()
    {
        using var screen = Screens.Create(writes: "\e[32mgo");
        _ = screen.Snapshot();

        var palette = Screens.Colors.Palette.ToArray();
        palette[2] = new Rgb(1, 2, 3);
        screen.SetColors(Screens.Colors with { Palette = palette, Background = new Rgb(9, 9, 9) });
        var frame = screen.Snapshot();

        Assert.Equal(new Rgb(1, 2, 3), frame.Rows[0].Runs[0].Foreground);
        Assert.Equal(new Rgb(9, 9, 9), frame.Background);
        Assert.Equal(Screens.Colors.Foreground, frame.Foreground);
    }

    /// <summary>Wide characters take two columns and combining marks stay on their cell.</summary>
    [Fact]
    public void WideCharactersTakeTwoColumnsAndCombiningMarksStayOnTheirCell()
    {
        using var screen = Screens.Create(writes: "a\u6f22b e\u0301");

        var row = screen.Snapshot().Rows[0];

        Assert.Equal("a\u6f22b e\u0301", row.Text);
        var wide = Assert.Single(row.Runs, static run => run.Columns == 2 && run.Text == "\u6f22");
        Assert.Equal(1, wide.Column);
        var last = row.Runs[^1];
        Assert.Equal((3, 3), (last.Column, last.Columns));
    }

    /// <summary>Reverse video and background only cells are reported.</summary>
    [Fact]
    public void ReverseVideoAndBackgroundOnlyCellsAreReported()
    {
        using var screen = Screens.Create(writes: "\e[7mr\e[0m\e[44m  \e[0m");

        var runs = screen.Snapshot().Rows[0].Runs;

        Assert.Equal(TerminalStyle.Inverse, runs[0].Style);
        Assert.Equal(Screens.Colors.Palette[4], runs[1].Background);
        Assert.Equal(2, runs[1].Columns);
    }

    /// <summary>Hyperlinks split runs.</summary>
    [Fact]
    public void HyperlinksSplitRuns()
    {
        using var screen = Screens.Create(writes: "a \e]8;;https://example.org/x\e\\link\e]8;;\e\\ b");

        var runs = screen.Snapshot().Rows[0].Runs;

        Assert.Equal("https://example.org/x", Assert.Single(runs, static run => run.Text == "link").Link);
        Assert.Null(runs[0].Link);
    }

    /// <summary>Unchanged rows are reused.</summary>
    [Fact]
    public void UnchangedRowsAreReused()
    {
        using var screen = Screens.Create(writes: "one\r\ntwo\r\n");
        var first = screen.Snapshot();

        var idle = screen.Snapshot();
        screen.Feed("three");
        var changed = screen.Snapshot();

        Assert.Same(first.Rows[0], idle.Rows[0]);
        Assert.Same(first.Rows[0], changed.Rows[0]);
        Assert.Equal("three", changed.Rows[2].Text);
        Assert.Equal((5, 2), (changed.Cursor.X, changed.Cursor.Y));
        Assert.True(changed.Cursor.Visible);
    }

    /// <summary>Resize reflows and scrollback scrolls.</summary>
    [Fact]
    public void ResizeReflowsAndScrollbackScrolls()
    {
        using var screen = Screens.Create(10, 3, "abcdefghij\r\n1\r\n2\r\n3\r\n4");

        screen.Resize(5, 3, 8, 16);
        var bar = screen.Scrollbar;
        Assert.Equal((5, "2\n3\n4"), (screen.Snapshot().Columns, screen.Snapshot().Text()));
        Assert.Equal(3, bar.Visible);
        Assert.Equal(bar.Total - 3, bar.Offset);

        screen.ScrollTo(0);
        Assert.Equal("abcde\nfghij\n1", screen.Snapshot().Text());
        screen.Scroll(1);
        Assert.Equal("fghij", screen.RowText(0));
        screen.ScrollToBottom();
        Assert.Equal("2\n3\n4", screen.Snapshot().Text());
    }

    /// <summary>Clear keeps only the cursor line.</summary>
    [Fact]
    public void ClearKeepsOnlyTheCursorLine()
    {
        using var screen = Screens.Create(20, 3, "1\r\n2\r\n3\r\n4\r\n$ ");

        screen.Clear();
        var frame = screen.Snapshot();

        Assert.Equal("$", frame.Text().TrimEnd());
        Assert.Equal((2, 0), (frame.Cursor.X, frame.Cursor.Y));
        Assert.Equal(3, frame.Scrollbar.Total);
    }

    /// <summary>Selection joins soft wrapped lines and follows output.</summary>
    [Fact]
    public void SelectionJoinsSoftWrappedLinesAndFollowsOutput()
    {
        using var screen = Screens.Create(5, 4, "abcdefgh   \r\nxy");
        screen.BeginSelection(0, 0);
        Assert.False(screen.HasSelection);
        screen.ExtendSelection(4, 1);

        Assert.Equal("abcdefgh", screen.SelectedText());
        var rows = screen.Snapshot().Rows;
        Assert.Equal(new TerminalSpan(0, 4), rows[0].Selection);
        Assert.NotNull(rows[1].Selection);

        // Two more lines push the first selected row into the scrollback.
        screen.Feed("\r\n\r\n\r\n");
        Assert.Equal("abcdefgh", screen.SelectedText());

        screen.ClearSelection();
        Assert.False(screen.HasSelection);
        Assert.Equal("", screen.SelectedText());
        Assert.All(screen.Snapshot().Rows, static row => Assert.Null(row.Selection));
    }

    /// <summary>Word line and all selection.</summary>
    [Fact]
    public void WordLineAndAllSelection()
    {
        using var screen = Screens.Create(writes: "foo bar\r\nbaz");

        screen.SelectWord(5, 0);
        Assert.Equal("bar", screen.SelectedText());
        screen.ExtendSelection(2, 1);
        Assert.Equal("bar\nbaz", screen.SelectedText());
        screen.SelectLine(1, 0);
        Assert.Equal("foo bar", screen.SelectedText());
        screen.SelectAll();
        Assert.Equal("foo bar\nbaz", screen.SelectedText());
    }

    /// <summary>Keys are encoded.</summary>
    [Theory]
    [InlineData((int)TerminalKey.C, (int)TerminalModifiers.Control, null, "\x03")]
    [InlineData((int)TerminalKey.ArrowUp, 0, null, "\e[A")]
    [InlineData((int)TerminalKey.Enter, 0, null, "\r")]
    [InlineData((int)TerminalKey.Backspace, 0, null, "\x7f")]
    [InlineData((int)TerminalKey.X, (int)TerminalModifiers.Alt, "x", "\ex")]
    [InlineData((int)TerminalKey.F5, 0, null, "\e[15~")]
    [InlineData((int)TerminalKey.Tab, (int)TerminalModifiers.Shift, null, "\e[Z")]
    [InlineData((int)TerminalKey.A, (int)TerminalModifiers.Shift, "A", "A")]
    public void KeysAreEncoded(int key, int modifiers, string? text, string expected)
    {
        using var screen = Screens.Create();

        var bytes = screen.EncodeKey((TerminalKey)key, (TerminalModifiers)modifiers, text);

        Assert.Equal(expected, Screens.Ascii(bytes));
    }

    /// <summary>Arrows follow the application cursor mode.</summary>
    [Fact]
    public void ArrowsFollowTheApplicationCursorMode()
    {
        using var screen = Screens.Create(writes: "\e[?1h");

        Assert.Equal("\eOA", Screens.Ascii(screen.EncodeKey(TerminalKey.ArrowUp, TerminalModifiers.None)));
    }

    /// <summary>Paste is cleaned and bracketed only when asked.</summary>
    [Fact]
    public void PasteIsCleanedAndBracketedOnlyWhenAsked()
    {
        using var screen = Screens.Create();

        Assert.Equal("a\rb [201~", Screens.Ascii(screen.EncodePaste("a\r\nb\e[201~")));
        screen.Feed("\e[?2004h");
        Assert.Equal("\e[200~a\nb \e[201~", Screens.Ascii(screen.EncodePaste("a\nb\0")));
    }

    /// <summary>Focus and mouse are sent only when tracked.</summary>
    [Fact]
    public void FocusAndMouseAreSentOnlyWhenTracked()
    {
        using var screen = Screens.Create();
        screen.Resize(20, 4, 10, 20);
        Assert.False(screen.MouseTracking);
        Assert.Empty(screen.EncodeFocus(true));
        Assert.Empty(Click(screen));

        screen.Feed("\e[?1004h\e[?1000h\e[?1006h\e[?1049h");

        Assert.True(screen.MouseTracking);
        Assert.True(screen.AlternateScreen);
        Assert.Equal("\e[I", Screens.Ascii(screen.EncodeFocus(true)));
        Assert.Equal("\e[<0;3;2M", Screens.Ascii(Click(screen)));

        static byte[] Click(TerminalScreen screen) => screen.EncodeMouse(
            TerminalMouseAction.Press, TerminalMouseButton.Left, TerminalModifiers.None, 25, 30, true);
    }

    /// <summary>Queries title folder bell and clipboard raise events.</summary>
    [Fact]
    public void QueriesTitleFolderBellAndClipboardRaiseEvents()
    {
        using var screen = Screens.Create();
        var replies = new List<string>();
        var events = new List<string>();
        screen.Output += bytes => replies.Add(Screens.Ascii(bytes));
        screen.TitleChanged += title => events.Add("title " + title);
        screen.WorkingDirectoryChanged += folder => events.Add("folder " + folder);
        screen.Bell += () => events.Add("bell");
        screen.ClipboardWriteRequested += text => events.Add("clipboard " + text);

        screen.Feed("ab\e[6n\e]0;hi\a\e]7;file://host/tmp/a%20b\e\\\a\e]52;c;aGVsbG8=\a");
        screen.Feed("\e]52;c;?\a\e[21t");

        Assert.Equal(["\e[1;3R"], replies);
        Assert.Equal(["title hi", "folder /tmp/a b", "bell", "clipboard hello"], events);
    }

    /// <summary>Disposed screens ignore calls.</summary>
    [Fact]
    public void DisposedScreensIgnoreCalls()
    {
        var screen = Screens.Create();
        screen.Dispose();
        screen.Dispose();

        screen.Feed("x");
        screen.Resize(30, 5, 8, 16);
        Assert.Empty(screen.EncodePaste("x"));
        Assert.Throws<ObjectDisposedException>(screen.Snapshot);
    }

    /// <summary>Windows gets one command line, which the C runtime must split back into the same arguments.</summary>
    [Fact]
    public void WindowsCommandLineIsQuoted()
    {
        var launch = new ProcessLaunch(@"C:\a b\sh.exe", ["plain", "", "say \"hi\"", @"end\ ", @"x\y"], null, null);

        Assert.Equal(
            "\"C:\\a b\\sh.exe\" plain \"\" \"say \\\"hi\\\"\" \"end\\ \" x\\y",
            PseudoTerminal.CommandLine(launch));
    }
}

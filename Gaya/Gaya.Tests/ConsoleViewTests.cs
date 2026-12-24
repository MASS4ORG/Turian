namespace Gaya.Tests;

/// <summary>The console view selects and copies text across lines and reports clicked links.</summary>
[Collection(SerialTests.Name)]
public sealed class ConsoleViewTests : IDisposable
{
    readonly Gui gui = new();
    readonly IInputHandler input = Substitute.For<IInputHandler>();
    readonly SKSurface surface = SKSurface.Create(new SKImageInfo(600, 300));
    readonly Font font = Font.FromFamilyName("sans-serif", 14);
    ConsoleView view = new();
    List<ConsoleLine> lines = [Line("alpha one"), Line("beta two"), Line("see http://x.io now")];
    long first;
    ConsoleLink? opened;

    /// <summary>Draws the log once so that it has a place on screen.</summary>
    public ConsoleViewTests()
    {
        gui.Input = input;
        input.MousePosition.Returns(new Vector2(-1, -1));
        input.PrevMousePosition.Returns(new Vector2(-1, -1));
        Draw();
        Draw();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        surface.Dispose();
        font.Dispose();
    }

    static ConsoleLine Line(string text) => new(text, [], ConsoleLinks.Find(text, null));

    void Draw()
    {
        gui.Time.Update(0.016);
        WorkbenchFrame.Render(gui, surface, font,
            g => opened = view.Render(g, "log", lines, 12f, firstLineNumber: first) ?? opened);
    }

    Vector2 At(int row, int column)
    {
        var content = WorkbenchFrame.Descendants(gui.RootNode!).First(static node => node.Id == "log/content").Rect;
        return new Vector2(content.X + column * view.Metrics.CellWidth,
            content.Y + (row + 0.5f) * view.Metrics.RowHeight);
    }

    void Drag(Vector2 from, Vector2 to)
    {
        input.MousePosition.Returns(from);
        Draw();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
        Draw();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        input.MousePosition.Returns(to);
        Draw();
        input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
        Draw();
    }

    string? Copied(KeyboardKey key = KeyboardKey.C)
    {
        input.ClearReceivedCalls();
        input.IsKeyDown(KeyboardKey.LeftControl).Returns(true);
        input.IsKeyPressed(key).Returns(true);
        Draw();
        input.IsKeyPressed(key).Returns(false);
        input.IsKeyDown(KeyboardKey.LeftControl).Returns(false);
        return input.ReceivedCalls().LastOrDefault(static call => call.GetMethodInfo().Name == "SetClipboardText")
            ?.GetArguments()[0] as string;
    }

    /// <summary>A drag over two lines copies exactly the covered text, and Escape clears it.</summary>
    [Fact]
    public void DraggingSelectsAcrossLines()
    {
        Drag(At(0, 6), At(1, 4));

        Assert.Equal("one\nbeta", Copied());

        input.IsKeyPressed(KeyboardKey.Escape).Returns(true);
        Draw();
        input.IsKeyPressed(KeyboardKey.Escape).Returns(false);
        Assert.Null(Copied());
    }

    /// <summary>A log that leaves Ctrl+C to its owner copies with Ctrl+Shift+C only.</summary>
    [Fact]
    public void CopyingCanNeedShift()
    {
        view = new ConsoleView { CopyNeedsShift = true };
        Draw();
        Drag(At(0, 6), At(0, 9));

        Assert.Null(Copied());
        input.IsKeyDown(KeyboardKey.LeftShift).Returns(true);
        Assert.Equal("one", Copied());
    }

    /// <summary>Ctrl+A selects the whole log.</summary>
    [Fact]
    public void ControlASelectsEverything()
    {
        Drag(At(0, 0), At(0, 0));
        Copied(KeyboardKey.A);

        Assert.Equal("alpha one\nbeta two\nsee http://x.io now", Copied());
    }

    /// <summary>A double click takes the word under the pointer.</summary>
    [Fact]
    public void DoubleClickSelectsAWord()
    {
        Drag(At(1, 2), At(1, 2));
        Drag(At(1, 2), At(1, 2));

        Assert.Equal("beta", Copied());
    }

    /// <summary>The selection stays on its text while old lines are dropped, and goes with them.</summary>
    [Fact]
    public void SelectionMovesWithDroppedLines()
    {
        Drag(At(0, 6), At(1, 4));

        lines = lines[1..];
        first = 1;
        Draw();
        Assert.Equal("beta", Copied());

        lines = lines[1..];
        first = 2;
        Draw();
        Assert.Null(Copied());
    }

    /// <summary>A click on a link reports it; a drag that starts on it only selects.</summary>
    [Fact]
    public void LinksOpenOnAPlainClickOnly()
    {
        Drag(At(2, 6), At(2, 18));
        Assert.Null(opened);

        Drag(At(2, 8), At(2, 8));
        Assert.Equal("http://x.io", opened?.Target);
    }

    void RightClick(Vector2 at)
    {
        input.MousePosition.Returns(at);
        Draw();
        input.IsMouseButtonPressed(GMouseButton.Right).Returns(true);
        input.IsMouseButtonDown(GMouseButton.Right).Returns(true);
        Draw();
        input.IsMouseButtonPressed(GMouseButton.Right).Returns(false);
        input.IsMouseButtonDown(GMouseButton.Right).Returns(false);
        Draw();
        Draw();
    }

    // Clicks an item of the open context menu.
    void Choose(int item)
    {
        var node = WorkbenchFrame.Descendants(gui.RootNode!)
            .Single(found => found.Id.EndsWith($"log/menu/v0/i{item}", StringComparison.Ordinal));
        Drag(node.Rect.Center, node.Rect.Center);
        Draw();
    }

    /// <summary>The context menu selects the whole log, copies it and opens the link it was opened on.</summary>
    [Fact]
    public void TheContextMenuSelectsCopiesAndOpensLinks()
    {
        view.Translate = static text => text;
        var added = 0;
        view.Menu = _ => added++;

        RightClick(At(0, 1));
        Choose(1);
        RightClick(At(0, 1));
        input.ClearReceivedCalls();
        Choose(0);
        input.Received().SetClipboardText("alpha one\nbeta two\nsee http://x.io now");

        RightClick(At(2, 6));
        Choose(2);

        Assert.Equal("http://x.io", opened?.Target);
        Assert.True(added > 0);
    }

    /// <summary>A line wider than the view scrolls sideways while a selection is dragged past its edge.</summary>
    [Fact]
    public void DraggingPastTheEdgeScrollsALongLine()
    {
        var text = string.Concat(Enumerable.Repeat("abcdefghij", 20));
        lines = [Line(text)];
        Draw();
        Draw();
        var from = At(0, 0);

        input.MousePosition.Returns(from);
        Draw();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
        Draw();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        input.MousePosition.Returns(new Vector2(700, from.Y));
        for (var frame = 0; frame < 60; frame++)
        {
            Draw();
        }

        input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
        Draw();

        Assert.True(At(0, 0).X < from.X);
        Assert.Equal(text, Copied());
    }

    /// <summary>Text outside ASCII is drawn glyph by glyph and still selected by column.</summary>
    [Fact]
    public void OtherAlphabetsKeepTheirColumns()
    {
        lines = [Line("ab \ud83d\ude00 é cd"), Line("中文")];
        Draw();
        Draw();

        Drag(At(0, 0), At(1, 2));

        Assert.Equal("ab \ud83d\ude00 é cd\n中文", Copied());
    }
}

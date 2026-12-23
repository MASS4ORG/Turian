using System.Numerics;

namespace Gaya.TextEditor.Tests;

/// <summary>The Outline: its model follows the active document, asks again when the text settles and drops stale
/// answers; its panel lists the symbols and reveals one on a click.</summary>
public sealed class OutlineTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly OpenTextDocuments registry = new();
    readonly HeadlessGui gui = new();
    TextWorkspaceDocument? active;

    public void Dispose()
    {
        gui.Dispose();
        folder.Dispose();
    }

    static OutlineSymbol Symbol(string name, int line = 0, string kind = "Class", params OutlineSymbol[] children) =>
        new(name, kind, string.Empty, line, 0, children);

    OutlineModel Model(TimeSpan? debounce = null) => new(() => active) { Debounce = debounce ?? TimeSpan.Zero };

    TextWorkspaceDocument Open(string name, string text, IOutlineProvider? provider)
    {
        folder.Write(name, text);
        var document = folder.Open(name, registry: registry);
        document.SetOutline(provider);
        return document;
    }

    static IOutlineProvider Provider(params Func<Task<IReadOnlyList<OutlineSymbol>?>>[] answers)
    {
        var provider = Substitute.For<IOutlineProvider>();
        var next = 0;
        provider.GetSymbolsAsync(Arg.Any<TextSnapshot>(), Arg.Any<CancellationToken>())
            .Returns(_ => answers[Math.Min(next++, answers.Length - 1)]());
        return provider;
    }

    static Func<Task<IReadOnlyList<OutlineSymbol>?>> Listed(params OutlineSymbol[] symbols) =>
        () => Task.FromResult<IReadOnlyList<OutlineSymbol>?>(symbols);

    /// <summary>Without a text document there is nothing to list, and a document that nothing lists symbols for says
    /// so.</summary>
    [Fact]
    public void WithoutADocumentOrAProviderTheModelSaysSo()
    {
        var model = Model();
        model.Update();
        Assert.Equal(OutlineState.NoDocument, model.State);

        active = Open("a.txt", "x", null);
        model.Update();

        Assert.Equal(OutlineState.Unavailable, model.State);
        Assert.Empty(model.Symbols);
    }

    /// <summary>The symbols of the active document arrive on the next update and Reveal moves its caret.</summary>
    [Fact]
    public async Task TheSymbolsOfTheActiveDocumentAreListedAndRevealed()
    {
        active = Open("a.txt", "one\ntwo\nthree", Provider(Listed(Symbol("A", 0, "Class", Symbol("B", 2, "Method")))));
        var model = Model();

        model.Update();
        Assert.Equal(OutlineState.Loading, model.State);
        await model.Idle;
        model.Update();

        Assert.Equal(OutlineState.Ready, model.State);
        var child = model.Symbols[0].Children[0];
        Assert.Equal("B", child.Name);
        model.Reveal(child);
        Assert.Equal(8, active.State.Document.Primary.Caret);
    }

    /// <summary>The symbols are asked for again only after the text rests, and an unchanged text asks once.</summary>
    [Fact]
    public async Task AnEditAsksAgainAfterTheDebounce()
    {
        var provider = Provider(Listed(Symbol("A")), Listed(Symbol("A"), Symbol("B")));
        active = Open("a.txt", "text", provider);
        var model = Model(TimeSpan.FromHours(1));
        model.Update();
        await model.Idle;
        model.Update();
        model.Update();

        active.State.ApplyEdits([new TextEdit(0, 0, "x")]);
        model.Update();
        await model.Idle;
        model.Update();
        _ = provider.Received(1).GetSymbolsAsync(Arg.Any<TextSnapshot>(), Arg.Any<CancellationToken>());
        Assert.Single(model.Symbols);

        model.Debounce = TimeSpan.Zero;
        model.Update();
        await model.Idle;
        model.Update();

        _ = provider.Received(2).GetSymbolsAsync(Arg.Any<TextSnapshot>(), Arg.Any<CancellationToken>());
        Assert.Equal(["A", "B"], model.Symbols.Select(static symbol => symbol.Name));
    }

    /// <summary>A request an edit replaced is cancelled, and its late answer does not replace the newer one.</summary>
    [Fact]
    public async Task AStaleAnswerIsDropped()
    {
        var first = new TaskCompletionSource<IReadOnlyList<OutlineSymbol>?>();
        CancellationToken firstToken = default;
        var provider = Substitute.For<IOutlineProvider>();
        var calls = 0;
        provider.GetSymbolsAsync(Arg.Any<TextSnapshot>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (calls++ > 0)
            {
                return Task.FromResult<IReadOnlyList<OutlineSymbol>?>([Symbol("new")]);
            }

            firstToken = call.Arg<CancellationToken>();
            return first.Task;
        });
        active = Open("a.txt", "text", provider);
        var model = Model();
        model.Update();

        active.State.ApplyEdits([new TextEdit(0, 0, "x")]);
        model.Update();
        await model.Idle;
        first.SetResult([Symbol("old")]);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        model.Update();

        Assert.True(firstToken.IsCancellationRequested);
        Assert.Equal(["new"], model.Symbols.Select(static symbol => symbol.Name));
    }

    /// <summary>Another active document resets the list, cancels the request and lists its own symbols.</summary>
    [Fact]
    public async Task AnotherActiveDocumentReplacesTheList()
    {
        var first = Open("a.txt", "a", Provider(Listed(Symbol("fromA"))));
        var second = Open("b.txt", "b", Provider(Listed(Symbol("fromB"))));
        var model = Model();
        active = first;
        model.Update();
        await model.Idle;
        model.Update();

        active = second;
        model.Update();
        Assert.Empty(model.Symbols);
        Assert.Equal(OutlineState.Loading, model.State);
        await model.Idle;
        model.Update();

        Assert.Equal(["fromB"], model.Symbols.Select(static symbol => symbol.Name));
        Assert.Same(second, model.Document);
    }

    /// <summary>A provider that cannot list yet, or throws, leaves the outline unavailable and is not asked every
    /// frame.</summary>
    [Fact]
    public async Task AProviderThatCannotListIsAskedAgainOnlyAfterAPause()
    {
        var provider = Provider(static () => Task.FromResult<IReadOnlyList<OutlineSymbol>?>(null),
            static () => throw new InvalidOperationException("No server"));
        active = Open("a.txt", "a", provider);
        var model = Model();

        model.Update();
        await model.Idle;
        model.Update();
        model.Update();

        Assert.Equal(OutlineState.Unavailable, model.State);
        _ = provider.Received(1).GetSymbolsAsync(Arg.Any<TextSnapshot>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Revealing without a document does nothing, and a disposed document is not asked.</summary>
    [Fact]
    public void RevealingWithoutADocumentDoesNothing()
    {
        var model = Model();
        model.Reveal(Symbol("A"));

        active = Open("a.txt", "a", Provider(Listed()));
        model.Update();
        active.Dispose();
        model.Reveal(Symbol("A", 5));
        model.Update();

        Assert.Throws<ArgumentNullException>(() => model.Reveal(null!));
    }

    /// <summary>The panel shows a tree only when there are symbols, and the kinds have their letters.</summary>
    [Fact]
    public async Task ThePanelIsEmptyWithoutADocumentAndListsSymbolsAsATree()
    {
        var model = Model();
        var panel = new OutlinePanel(model);
        gui.Frame(panel.Render);
        Assert.Null(gui.Find("gaya.text.outline/tree"));

        active = Open("a.txt", "one\ntwo", Provider(Listed(Symbol("A", 0, "Class", Symbol("B", 1, "Method")))));
        gui.Frame(panel.Render);
        await model.Idle;
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);

        Assert.NotNull(gui.Find("gaya.text.outline/tree"));
        Assert.NotNull(gui.Find("treeview/row0"));
        Assert.NotNull(gui.Find("treeview/row1"));
        var rect = gui.Find("treeview/row1")!.Rect;
        gui.Input.MoveTo(new Vector2(rect.X + rect.W - 20, rect.Y + rect.H / 2f));
        gui.Frame(panel.Render);
        gui.Input.Press(MouseButton.Left);
        gui.Frame(panel.Render);
        gui.Input.Release(MouseButton.Left);
        gui.Frame(panel.Render);

        Assert.Equal(4, active.State.Document.Primary.Caret);
    }

    /// <summary>A document without symbols says so, and every symbol kind has a letter.</summary>
    [Theory]
    [InlineData("Class", "C")]
    [InlineData("Method", "M")]
    [InlineData("Property", "P")]
    [InlineData("Namespace", "N")]
    [InlineData("Key", "·")]
    public void KindsHaveLetters(string kind, string letter) => Assert.Equal(letter, OutlinePanel.Letter(kind));

    /// <summary>An empty answer is a document with no symbols, not an unavailable outline.</summary>
    [Fact]
    public async Task AnEmptyAnswerSaysNoSymbolsWereFound()
    {
        active = Open("a.txt", "a", Provider(Listed()));
        var model = Model();
        model.Update();
        await model.Idle;
        model.Update();

        Assert.Equal(OutlineState.Ready, model.State);
    }
}

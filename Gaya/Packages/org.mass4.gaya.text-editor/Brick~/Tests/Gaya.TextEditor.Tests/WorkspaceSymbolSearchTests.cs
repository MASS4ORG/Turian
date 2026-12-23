using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Tests;

/// <summary>Go to Symbol in Workspace: the query rests before it is searched, an older answer is dropped, and a choice
/// opens the file through the source opener.</summary>
public sealed class WorkspaceSymbolSearchTests
{
    static WorkspaceSymbolItem Item(string name, int line = 0, int character = 0) =>
        new(name, "Class", "Ns", Path.Combine(Path.GetTempPath(), "gaya-sym", name + ".cs"), line, character);

    static WorkspaceSymbolSearch Search(IWorkspaceSymbolSource? source, ISourceOpener? opener = null) =>
        new(source, opener, NullLogger.Instance) { Debounce = TimeSpan.Zero };

    static IWorkspaceSymbolSource Source(Func<string, Task<IReadOnlyList<WorkspaceSymbolItem>>> answer)
    {
        var source = Substitute.For<IWorkspaceSymbolSource>();
        source.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => answer(call.Arg<string>()));
        return source;
    }

    /// <summary>Typing searches, an empty query does not, and the answer is taken in on the next update.</summary>
    [Fact]
    public async Task AQueryIsSearchedAndAnswered()
    {
        var source = Source(static query => Task.FromResult<IReadOnlyList<WorkspaceSymbolItem>>([Item(query)]));
        var search = Search(source);
        search.Open();
        search.Update();
        _ = source.DidNotReceive().SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

        search.Query = " Widget ";
        search.Update();
        Assert.True(search.IsSearching);
        await search.Idle;
        search.Update();

        Assert.False(search.IsSearching);
        Assert.Equal(["Widget"], search.Results.Select(static item => item.Name));
        _ = source.Received(1).SearchAsync("Widget", Arg.Any<CancellationToken>());

        search.Query = "";
        search.Update();
        Assert.Empty(search.Results);
    }

    /// <summary>A query that has not rested is not searched yet.</summary>
    [Fact]
    public void TheQueryMustRestBeforeItIsSearched()
    {
        var source = Source(static _ => Task.FromResult<IReadOnlyList<WorkspaceSymbolItem>>([]));
        var search = Search(source);
        search.Debounce = TimeSpan.FromHours(1);
        search.Open();

        search.Query = "a";
        search.Update();

        Assert.False(search.IsSearching);
        _ = source.DidNotReceive().SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>The answer of a query that was typed over arrives late and changes nothing.</summary>
    [Fact]
    public async Task AnOlderAnswerIsDropped()
    {
        var first = new TaskCompletionSource<IReadOnlyList<WorkspaceSymbolItem>>();
        CancellationToken firstToken = default;
        var source = Substitute.For<IWorkspaceSymbolSource>();
        source.SearchAsync("old", Arg.Any<CancellationToken>()).Returns(call =>
        {
            firstToken = call.Arg<CancellationToken>();
            return first.Task;
        });
        source.SearchAsync("new", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<WorkspaceSymbolItem>>([Item("fresh")]));
        var search = Search(source);
        search.Open();
        search.Query = "old";
        search.Update();

        search.Query = "new";
        search.Update();
        await search.Idle;
        first.SetResult([Item("stale")]);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        search.Update();

        Assert.True(firstToken.IsCancellationRequested);
        Assert.Equal(["fresh"], search.Results.Select(static item => item.Name));
    }

    /// <summary>A failing search shows its message; no source means no search at all.</summary>
    [Fact]
    public async Task AFailingSourceShowsTheErrorAndNoSourceSearchesNothing()
    {
        var search = Search(Source(static _ => throw new InvalidOperationException("The server is gone")));
        search.Open();
        search.Query = "a";
        search.Update();
        await search.Idle;
        search.Update();

        Assert.Equal("The server is gone", search.Error);
        Assert.Empty(search.Results);

        var none = Search(null);
        none.Open();
        none.Query = "a";
        none.Update();
        Assert.False(none.IsAvailable);
        Assert.False(none.IsSearching);
    }

    /// <summary>Choosing a match opens its place at a one-based position and closes the box; a refusal keeps it open
    /// with a message.</summary>
    [Fact]
    public async Task ChoosingAMatchOpensItAndClosesTheBox()
    {
        var opener = Substitute.For<ISourceOpener>();
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(true, false);
        var search = Search(Source(static _ => Task.FromResult<IReadOnlyList<WorkspaceSymbolItem>>([])), opener);
        var item = Item("Widget", 4, 7);
        search.Open();

        Assert.True(await search.ChooseAsync(item));
        Assert.False(search.IsOpen);
        _ = opener.Received(1).OpenAsync(item.Path, 5, 8, Arg.Any<CancellationToken>());

        search.Open();
        Assert.False(await search.ChooseAsync(item));
        Assert.True(search.IsOpen);
        Assert.Equal("The file could not be opened.", search.Error);
    }

    /// <summary>A host without an opener, or an opener that throws, reports it.</summary>
    [Fact]
    public async Task MissingOrFailingOpenersAreReported()
    {
        var item = Item("Widget");
        var bare = Search(null);
        Assert.False(await bare.ChooseAsync(item));
        Assert.Equal("This host cannot open files.", bare.Error);

        var opener = Substitute.For<ISourceOpener>();
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns<Task<bool>>(static _ => throw new IOException("Editor is gone"));
        var failing = Search(null, opener);
        Assert.False(await failing.ChooseAsync(item));
        Assert.Equal("Editor is gone", failing.Error);
    }

    /// <summary>Closing the box drops the query and the results.</summary>
    [Fact]
    public async Task ClosingForgetsTheSearch()
    {
        var search = Search(Source(static query => Task.FromResult<IReadOnlyList<WorkspaceSymbolItem>>([Item(query)])));
        search.Open();
        search.Query = "a";
        search.Update();
        await search.Idle;
        search.Update();
        Assert.NotEmpty(search.Results);

        search.Close();

        Assert.False(search.IsOpen);
        Assert.Empty(search.Results);
        Assert.Equal(string.Empty, search.Query);
    }
}

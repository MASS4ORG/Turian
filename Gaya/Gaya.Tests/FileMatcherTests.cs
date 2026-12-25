namespace Gaya.Tests;

/// <summary>Go to File's query parsing and ranking, and the command palette's filter.</summary>
public sealed class FileMatcherTests
{
    static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gaya-match"));

    static GoToEntry Entry(string relative) => GoToEntry.Of(Root, Path.Combine(Root, relative));

    static string[] Match(string query, params string[] files) =>
        [.. FileMatcher.Match([.. files.Select(Entry)], query).Select(static file => file.Relative)];

    /// <summary>A path is split into the folder below the root and the file name.</summary>
    [Fact]
    public void AnEntrySplitsFolderAndName()
    {
        var nested = Entry("a/b/c.cs");

        Assert.Equal(("c.cs", "a/b", "a/b/c.cs"), (nested.Name, nested.Folder, nested.Relative));
        Assert.Equal(string.Empty, Entry("c.cs").Folder);
    }

    /// <summary>A trailing line, or line and column, is split off the text.</summary>
    [Theory]
    [InlineData("name", "name", 0, 0)]
    [InlineData(" name:12 ", "name", 12, 0)]
    [InlineData("name:12:5", "name", 12, 5)]
    [InlineData("name:", "name", 0, 0)]
    [InlineData("name:12:", "name", 12, 0)]
    [InlineData("a\\b:x", "a/b:x", 0, 0)]
    public void APositionIsSplitOffTheQuery(string query, string text, int line, int column) =>
        Assert.Equal(new FileQuery(text, line, column), FileQuery.Parse(query));

    /// <summary>Exact name, prefix, substring, word initials and letters in order rank in that order.</summary>
    [Fact]
    public void BetterMatchesComeFirst()
    {
        string[] files = ["xwxfxl.cs", "WorkspaceFileList.cs", "a.wfl.cs", "wfl-notes.md", "wfl", "other.txt"];

        Assert.Equal(["wfl", "wfl-notes.md", "a.wfl.cs", "WorkspaceFileList.cs", "xwxfxl.cs"], Match("wfl", files));
    }

    /// <summary>Within a rank the shorter path comes first.</summary>
    [Fact]
    public void ShorterPathsComeFirst() =>
        Assert.Equal(["a/main.cs", "a/b/main.cs"], Match("main", "a/b/main.cs", "a/main.cs"));

    /// <summary>The folders only count when the query holds a slash.</summary>
    [Fact]
    public void ASlashMatchesTheRelativePath()
    {
        Assert.Empty(Match("src", "src/app.cs"));
        Assert.Equal(["src/app.cs"], Match("src/app", "src/app.cs", "lib/app.cs"));
    }

    /// <summary>
    /// At most <see cref="FileMatcher.Limit"/> files come back, the best ones, and all of them without a query.
    /// </summary>
    [Fact]
    public void TheListIsBounded()
    {
        var files = Enumerable.Range(0, 500).Select(static index => $"item{index:D3}.txt").Append("item").ToArray();

        var matched = Match("item", files);

        Assert.Equal(FileMatcher.Limit, matched.Length);
        Assert.Equal("item", matched[0]);
        Assert.Equal("item000.txt", matched[1]);
        Assert.Equal(FileMatcher.Limit, Match("", files).Length);
    }

    /// <summary>Commands must hold every word; titles starting with the query come first, then word starts.</summary>
    [Fact]
    public void CommandsAreFilteredByWords()
    {
        string[] titles = ["File: Save All", "Edit: Autosave all", "Save all now", "File: Save", "View: Files"];
        string[] Filter(string query) => [.. CommandFilter.Match(titles, query, static title => title)];

        Assert.Equal(["Save all now", "File: Save All", "Edit: Autosave all"], Filter("save all"));
        Assert.Equal(["File: Save", "File: Save All"], Filter(" file:  SAVE "));
        Assert.Equal(titles.Order(StringComparer.OrdinalIgnoreCase), Filter(""));
        Assert.Empty(Filter("nothing"));
    }
}

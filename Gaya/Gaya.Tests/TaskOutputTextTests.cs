namespace Gaya.Tests;

/// <summary>Task output loses its terminal escapes and gains links to the source locations it names.</summary>
public sealed class TaskOutputTextTests
{
    static readonly string Root = OperatingSystem.IsWindows() ? @"C:\work\app" : "/work/app";

    static string In(params string[] parts) => Path.Combine([Root, .. parts]);

    static IReadOnlyList<TaskOutputLink> Find(string text, params string[] existing)
    {
        var files = existing.Select(static part => In(part)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return TaskOutputText.Links(text, Root, files.Contains);
    }

    /// <summary>Colour, cursor and title escapes are removed and plain text is kept.</summary>
    [Theory]
    [InlineData("\u001b[31mred\u001b[0m text", "red text")]
    [InlineData("\u001b[1;32mOK\u001b[m", "OK")]
    [InlineData("\u001b[2K\u001b[1Gloading", "loading")]
    [InlineData("\u001b]0;title\u0007after", "after")]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    public void EscapesAreStripped(string raw, string expected) => Assert.Equal(expected, TaskOutputText.Clean(raw));

    /// <summary>A carriage return rewinds the line, so only what was written last is shown.</summary>
    [Fact]
    public void ACarriageReturnKeepsTheLastWrite()
    {
        Assert.Equal("done 100%", TaskOutputText.Clean("done  10%\rdone 100%"));
        Assert.Equal("text", TaskOutputText.Clean("text\r"));
    }

    /// <summary>MSBuild and csc print <c>path(line,column)</c>.</summary>
    [Fact]
    public void ParenthesizedLocationsAreLinked()
    {
        var text = $"{In("src", "Program.cs")}(12,5): error CS1002: ; expected [{In("app.csproj")}]";

        var link = Assert.Single(Find(text, Path.Combine("src", "Program.cs")));

        Assert.Equal(In("src", "Program.cs"), link.Path);
        Assert.Equal((12, 5), (link.Line, link.Column));
        Assert.Equal($"{In("src", "Program.cs")}(12,5)", text.Substring(link.Start, link.Length));
    }

    /// <summary>A location with a line only, or with an end position, still links to its start.</summary>
    [Fact]
    public void LinesWithoutColumnsAndRangesAreLinked()
    {
        var one = Assert.Single(Find("Program.cs(7): warning CS0168", "Program.cs"));
        Assert.Equal((7, 0), (one.Line, one.Column));

        var range = Assert.Single(Find("Program.cs(7,3,9,4): error", "Program.cs"));
        Assert.Equal((7, 3), (range.Line, range.Column));
    }

    /// <summary>Compilers and test runners also print <c>path:line:column</c> and <c>path:line N</c>.</summary>
    [Fact]
    public void ColonLocationsAreLinked()
    {
        var generic = Assert.Single(Find("src/main.rs:30:9: warning: unused", Path.Combine("src", "main.rs")));
        Assert.Equal((30, 9), (generic.Line, generic.Column));

        var trace = Assert.Single(Find($"   at Tests.Run() in {In("Tests.cs")}:line 42", "Tests.cs"));
        Assert.Equal(In("Tests.cs"), trace.Path);
        Assert.Equal((42, 0), (trace.Line, trace.Column));
    }

    /// <summary>A path with spaces links when it is rooted, as MSBuild prints a solution under Program Files.</summary>
    [Fact]
    public void RootedPathsMayHoldSpaces()
    {
        var path = OperatingSystem.IsWindows() ? @"C:\My Games\Space Run\Player.cs" : "/my games/Player.cs";
        var text = $"{path}(3,4): error CS0103";

        var link = Assert.Single(TaskOutputText.Links(text, null, file => file == path));

        Assert.Equal(path, link.Path);
        Assert.Equal((3, 4), (link.Line, link.Column));
    }

    /// <summary>A sentence between two rooted paths is not mistaken for one path with spaces.</summary>
    [Fact]
    public void ARootedPathBeforeAnotherDoesNotSwallowIt()
    {
        var path = In("b.cs");

        var link = Assert.Single(TaskOutputText.Links($"{In("a.cs")} includes {path}(3,4)", null, file => file == path));

        Assert.Equal(path, link.Path);
    }

    /// <summary>Several locations in one line each get a link, in order.</summary>
    [Fact]
    public void SeveralLocationsAreLinkedInOrder()
    {
        var links = Find("A.cs(1,2): error; see B.cs:3:4", "A.cs", "B.cs");

        Assert.Equal([In("A.cs"), In("B.cs")], links.Select(static link => link.Path));
        Assert.True(links[0].Start < links[1].Start);
    }

    /// <summary>Only files that exist are linked; times, URLs, versions and plain text are not.</summary>
    [Theory]
    [InlineData("12:30:45 started")]
    [InlineData("see https://example.com:8080/page")]
    [InlineData("Microsoft .NET 10.0.3:12")]
    [InlineData("Missing.cs(3,4): error")]
    [InlineData("call foo(3)")]
    [InlineData("")]
    public void NonFilesAreNotLinked(string text) => Assert.Empty(Find(text, "Program.cs"));

    /// <summary>Without a folder a relative path has nothing to resolve against, so it is not linked.</summary>
    [Fact]
    public void RelativePathsNeedAFolder() =>
        Assert.Empty(TaskOutputText.Links("Program.cs(3,4): error", null, static _ => true));

    /// <summary>A location with a zero or absurd line is not a place.</summary>
    [Fact]
    public void InvalidLinesAreNotLinked()
    {
        Assert.Empty(Find("Program.cs(0,1): error", "Program.cs"));
        Assert.Empty(Find("Program.cs(99999999999,1): error", "Program.cs"));
    }

    /// <summary>The links of the real file system point at files that exist.</summary>
    [Fact]
    public void TheFileSystemDecidesByDefault()
    {
        using var folder = new TempFolder();
        var file = Path.Combine(folder.Path, "Real.cs");
        File.WriteAllText(file, string.Empty);

        var link = Assert.Single(TaskOutputText.Links("Real.cs(2,3): error", folder.Path));
        Assert.Equal(file, link.Path);
        Assert.Empty(TaskOutputText.Links("Fake.cs(2,3): error", folder.Path));
        Assert.Throws<ArgumentNullException>(static () => TaskOutputText.Clean(null!));
        Assert.Throws<ArgumentNullException>(static () => TaskOutputText.Links(null!, null));
    }

    sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("gaya-task-links-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

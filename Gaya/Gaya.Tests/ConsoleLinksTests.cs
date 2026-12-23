namespace Gaya.Tests;

/// <summary>Console lines gain links to the source locations, files, folders and addresses they name.</summary>
public sealed class ConsoleLinksTests
{
    static readonly string Root = OperatingSystem.IsWindows() ? @"C:\work\app" : "/work/app";

    static string In(params string[] parts) => Path.Combine([Root, .. parts]);

    static IReadOnlyList<ConsoleLink> Find(string text, params string[] existing)
    {
        var files = existing.Select(static part => In(part)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ConsoleLinks.Find(text, Root, files.Contains);
    }

    /// <summary>A rooted folder or file without a line links, as the studio's own log prints them.</summary>
    [Fact]
    public void BareFoldersAndFilesAreLinked()
    {
        var folder = In("Bricks", "org.mass4.gaya.csharp");
        var text = $"Studio package org.mass4.gaya.csharp 0.1.0 loaded from {folder}.";

        var link = Assert.Single(Find(text, Path.Combine("Bricks", "org.mass4.gaya.csharp")));

        Assert.Equal((folder, 0, 0), (link.Target, link.Line, link.Column));
        Assert.Equal(folder, text.Substring(link.Start, link.Length));
        Assert.Equal(In("src"), Assert.Single(Find("(in ./src)", "src")).Target);
        Assert.Empty(Find("Program.cs built", "Program.cs"));
    }

    /// <summary>A <c>file://</c> address links to the decoded local file, with the position it names.</summary>
    [Fact]
    public void FileAddressesAreLinked()
    {
        var path = In("My Formatter.cs");
        var address = new Uri(path).AbsoluteUri;

        var sentence = $"{address}: There are no fixes here.";
        var plain = Assert.Single(ConsoleLinks.Find(sentence, null, file => file == path));
        var positioned = Assert.Single(ConsoleLinks.Find($"at {address}:12:3", null, file => file == path));

        Assert.Equal((path, 0, address.Length), (plain.Target, plain.Line, plain.Length));
        Assert.Equal((path, 12, 3), (positioned.Target, positioned.Line, positioned.Column));
    }

    /// <summary>Printed text never makes the file system look at a network share.</summary>
    [Theory]
    [InlineData(@"\\server\share\a.cs(1,2): error")]
    [InlineData(@"see \\server\share")]
    [InlineData("//server/share/a.cs:3")]
    [InlineData("file://server/share/a.cs")]
    public void NetworkSharesAreNotLookedAt(string text) =>
        Assert.Empty(ConsoleLinks.Find(text, Root, static path => path.StartsWith("//") || path.StartsWith(@"\\")
            ? throw new InvalidOperationException(path)
            : false));

    /// <summary>Web addresses link without the punctuation around them, keeping balanced brackets.</summary>
    [Theory]
    [InlineData("see https://example.com:8080/page.", "https://example.com:8080/page")]
    [InlineData("(http://example.com/a_(b)), then", "http://example.com/a_(b)")]
    [InlineData("'https://example.com/x?y=1'", "https://example.com/x?y=1")]
    public void WebAddressesAreLinked(string text, string url)
    {
        var link = Assert.Single(Find(text));

        Assert.True(link.IsUrl);
        Assert.Equal(url, link.Target);
        Assert.Equal(url, text.Substring(link.Start, link.Length));
    }

    /// <summary>Windows and home paths link; a very long line is searched only so far.</summary>
    [Fact]
    public void WindowsHomeAndLongLinesAreHandled()
    {
        const string windows = @"C:\work\App.cs";
        var home = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "notes.txt");

        var bracketed = Assert.Single(ConsoleLinks.Find($"open [{windows}]", null, static p => p == windows));
        Assert.Equal(windows, bracketed.Target);
        Assert.Equal(3, Assert.Single(ConsoleLinks.Find($"{windows}(3,1)", null, static p => p == windows)).Line);
        Assert.Equal(home, Assert.Single(ConsoleLinks.Find("in ~/notes.txt", null, p => p == home)).Target);
        Assert.Empty(ConsoleLinks.Find(new string('a', 100_000) + " /x/y", null, static _ => true));
        Assert.Single(ConsoleLinks.Find("/x/y " + new string('/', 100_000), null, static _ => true));
    }

    /// <summary>MSBuild and csc print <c>path(line,column)</c>.</summary>
    [Fact]
    public void ParenthesizedLocationsAreLinked()
    {
        var text = $"{In("src", "Program.cs")}(12,5): error CS1002: ; expected [{In("app.csproj")}]";

        var link = Assert.Single(Find(text, Path.Combine("src", "Program.cs")));

        Assert.Equal(In("src", "Program.cs"), link.Target);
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
        Assert.Equal(In("Tests.cs"), trace.Target);
        Assert.Equal((42, 0), (trace.Line, trace.Column));
    }

    /// <summary>A path with spaces links when it is rooted, as MSBuild prints a solution under Program Files.</summary>
    [Fact]
    public void RootedPathsMayHoldSpaces()
    {
        var path = OperatingSystem.IsWindows() ? @"C:\My Games\Space Run\Player.cs" : "/my games/Player.cs";
        var text = $"{path}(3,4): error CS0103";

        var link = Assert.Single(ConsoleLinks.Find(text, null, file => file == path));

        Assert.Equal(path, link.Target);
        Assert.Equal((3, 4), (link.Line, link.Column));
    }

    /// <summary>A sentence between two rooted paths is not mistaken for one path with spaces.</summary>
    [Fact]
    public void ARootedPathBeforeAnotherDoesNotSwallowIt()
    {
        var path = In("b.cs");

        var link = Assert.Single(ConsoleLinks.Find($"{In("a.cs")} includes {path}(3,4)", null, file => file == path));

        Assert.Equal(path, link.Target);
    }

    /// <summary>Several locations in one line each get a link, in order.</summary>
    [Fact]
    public void SeveralLocationsAreLinkedInOrder()
    {
        var links = Find("A.cs(1,2): error; see B.cs:3:4", "A.cs", "B.cs");

        Assert.Equal([In("A.cs"), In("B.cs")], links.Select(static link => link.Target));
        Assert.True(links[0].Start < links[1].Start);
    }

    /// <summary>Only files that exist are linked; times, URLs, versions and plain text are not.</summary>
    [Theory]
    [InlineData("12:30:45 started")]
    [InlineData("Microsoft .NET 10.0.3:12")]
    [InlineData("Missing.cs(3,4): error")]
    [InlineData("call foo(3)")]
    [InlineData("")]
    public void NonFilesAreNotLinked(string text) => Assert.Empty(Find(text, "Program.cs"));

    /// <summary>Without a folder a relative path has nothing to resolve against, so it is not linked.</summary>
    [Fact]
    public void RelativePathsNeedAFolder() =>
        Assert.Empty(ConsoleLinks.Find("Program.cs(3,4): error", null, static _ => true));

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

        var link = Assert.Single(ConsoleLinks.Find("Real.cs(2,3): error", folder.Path));
        Assert.Equal(file, link.Target);
        Assert.Empty(ConsoleLinks.Find("Fake.cs(2,3): error", folder.Path));
        Assert.Throws<ArgumentNullException>(static () => ConsoleLinks.Find(null!, null));
    }

    sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("gaya-task-links-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    /// <summary>A path under the home folder is looked up there, and one the system rejects is no link.</summary>
    [Fact]
    public void HomePathsExpandAndImpossibleOnesAreIgnored()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var expected = Path.Combine(home, "notes", "a.txt");

        var link = Assert.Single(ConsoleLinks.Find("~/notes/a.txt", null, path => path == expected));
        var rejected = ConsoleLinks.Find("/tmp/a.txt", null,
            static _ => throw new NotSupportedException("no such path"));

        Assert.Equal(expected, link.Target);
        Assert.Empty(rejected);
    }
}

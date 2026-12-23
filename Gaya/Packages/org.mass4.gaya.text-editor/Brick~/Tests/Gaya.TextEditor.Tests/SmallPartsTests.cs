namespace Gaya.TextEditor.Tests;

public sealed class SmallPartsTests
{
    [Theory]
    [InlineData("12", 12, 1)]
    [InlineData("12:5", 12, 5)]
    [InlineData("  7 : 3 ", 7, 3)]
    [InlineData("12:", 12, 1)]
    public void ReadsALineAndAnOptionalColumn(string text, int line, int column)
    {
        Assert.True(GoToLine.TryParse(text, out var parsedLine, out var parsedColumn));
        Assert.Equal((line, column), (parsedLine, parsedColumn));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("3:0")]
    [InlineData("3:x")]
    [InlineData(":5")]
    [InlineData("1:2:3")]
    [InlineData("99999999999")]
    public void RejectsTextThatIsNotAPosition(string? text)
    {
        Assert.False(GoToLine.TryParse(text, out var line, out _));
        Assert.Equal(0, line);
    }

    [Theory]
    [InlineData(".txt .md", new[] { ".txt", ".md" })]
    [InlineData("txt,md;json", new[] { ".txt", ".md", ".json" })]
    [InlineData("  .A\t.b\r\n.A ", new[] { ".a", ".b" })]
    [InlineData("", new string[0])]
    public void SplitsTheExtensionListAtEverySeparator(string list, string[] expected)
    {
        var set = TextLanguages.ParseExtensions(list);

        Assert.Equal(expected.Order(), set.Select(static extension => extension.ToLowerInvariant()).Order());
        Assert.All(expected, extension => Assert.Contains(extension.ToUpperInvariant(), set));
    }

    [Fact]
    public void ReadsAMissingExtensionListAsEmpty()
    {
        Assert.Empty(TextLanguages.ParseExtensions(null));
    }

    [Theory]
    [InlineData("a.cs", "csharp")]
    [InlineData("a.CS", "csharp")]
    [InlineData("a.json", "json")]
    [InlineData("a.md", "markdown")]
    [InlineData("a.xml", "xml")]
    [InlineData("a.js", "javascript")]
    [InlineData("a.ts", "typescript")]
    [InlineData("a.py", "python")]
    [InlineData("a.pss", "pss")]
    [InlineData("a.ini", "ini")]
    [InlineData("a.csproj", "xml")]
    [InlineData("a.slnx", "xml")]
    [InlineData("a.txt", "plaintext")]
    [InlineData("README", "plaintext")]
    public void MapsAnExtensionToALanguage(string path, string language)
    {
        Assert.Equal(language, TextLanguages.ForPath(path));
    }

    [Fact]
    public void DefaultsListTheDocumentedExtensionsAndEditorOptions()
    {
        var preferences = new TextEditorPreferences();

        Assert.Contains(".csproj", TextLanguages.ParseExtensions(preferences.Extensions));
        Assert.Equal(4, preferences.TabSize);
        Assert.True(preferences.InsertSpaces);
        Assert.Equal(0f, preferences.FontSize);
    }

    [Fact]
    public void DeclaresASettingsPageTheHostAccepts()
    {
        var page = new SettingsPageDescriptor(new TextEditorPreferences());

        Assert.Equal("gaya.text-editor", page.Id);
        Assert.Equal("Text Editor", page.Title);
        Assert.Contains("Extensions", page.Defaults.Keys);
    }

    [Fact]
    public void ListsTheOpenDocumentsById()
    {
        using var folder = new TestFolder();
        folder.Write("a.txt", "a");
        var registry = new OpenTextDocuments();

        var document = folder.Open("a.txt", id: "one", registry: registry);

        Assert.Same(document, registry.Find("one"));
        Assert.Equal(1, registry.Count);
        Assert.Null(registry.Find("two"));
        document.Dispose();
        Assert.Null(registry.Find("one"));
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void KeepsADocumentOpenedAgainUnderTheSameIdWhenTheOldOneCloses()
    {
        using var folder = new TestFolder();
        folder.Write("a.txt", "a");
        var registry = new OpenTextDocuments();
        var first = folder.Open("a.txt", id: "one", registry: registry);

        var second = folder.Open("a.txt", id: "one", registry: registry);
        first.Dispose();

        Assert.Same(second, registry.Find("one"));
    }
}

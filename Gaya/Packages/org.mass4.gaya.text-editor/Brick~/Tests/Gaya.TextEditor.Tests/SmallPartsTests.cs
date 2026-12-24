using System.Reflection;
using System.Runtime.CompilerServices;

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
    [InlineData("a.cs", "csharp")]
    [InlineData("a.CS", "csharp")]
    [InlineData("tsconfig.json", "jsonc")]
    [InlineData("a.sln", "plaintext")]
    [InlineData(".env", "ini")]
    [InlineData("a.yml", "yaml")]
    [InlineData("README", null)]
    public void MapsAFileToALanguage(string path, string? language) =>
        Assert.Equal(language, FileLanguages.IdOf(path));

    [Fact]
    public void EveryLanguageButPlainTextHasAName()
    {
        var table = (System.Collections.IEnumerable)typeof(FileLanguages)
            .GetField("Table", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var ids = table.Cast<ITuple>().Select(static row => (string)row[0]!).ToList();

        Assert.Contains("yaml", ids);
        Assert.All(ids.Where(static id => id != FileLanguages.PlainText),
            static id => Assert.False(string.IsNullOrWhiteSpace(FileLanguages.NameOf(id))));
        Assert.Null(FileLanguages.NameOf(FileLanguages.PlainText));
        Assert.Null(FileLanguages.NameOf("unknown"));
    }

    [Fact]
    public void DefaultsListTheEditorOptions()
    {
        var preferences = new TextEditorPreferences();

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
        Assert.Contains("TabSize", page.Defaults.Keys);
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

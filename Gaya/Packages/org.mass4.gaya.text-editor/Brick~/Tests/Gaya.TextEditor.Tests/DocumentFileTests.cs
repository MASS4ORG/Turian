namespace Gaya.TextEditor.Tests;

public sealed class DocumentFileTests : IDisposable
{
    readonly TestFolder folder = new();

    public static TheoryData<string, string, bool> RoundTrips()
    {
        var cases = new TheoryData<string, string, bool>();
        foreach (var variant in new[] { "utf8", "utf8-bom", "utf16-le-bom", "utf16-be-bom" })
        {
            foreach (var lineBreak in new[] { "\n", "\r\n" })
            {
                cases.Add(variant, lineBreak, true);
                cases.Add(variant, lineBreak, false);
            }
        }

        return cases;
    }

    public void Dispose() => folder.Dispose();

    [Theory]
    [MemberData(nameof(RoundTrips))]
    public void SavesWithTheEncodingBomAndLineBreakItWasReadWith(string variant, string lineBreak,
        bool trailingBreak)
    {
        var original = $"héllo €{lineBreak}second line{lineBreak}third{(trailingBreak ? lineBreak : "")}";
        var path = folder.Write("a.txt", TextFileTests.Bytes(variant, original));
        var document = folder.Open("a.txt");
        Assert.Equal(original.Replace("\r\n", "\n"), document.State.Text);
        Assert.False(document.IsDirty);

        TestFolder.TypeAtEnd(document, "X");
        var result = document.Save();

        Assert.True(result.Succeeded);
        Assert.Equal(TextFileTests.Bytes(variant, original + "X"), File.ReadAllBytes(path));
        Assert.False(document.IsDirty);
        Assert.Equal(path, Assert.Single(Directory.GetFiles(folder.Root)));
    }

    [Fact]
    public void WritesTheLineBreakMostLinesUseAfterAnEditOfAMixedFile()
    {
        var path = folder.Write("a.txt", "a\r\nb\nc\r\nd");
        var document = folder.Open("a.txt");

        TestFolder.TypeAtEnd(document, "!");
        document.Save();

        Assert.Equal("a\r\nb\r\nc\r\nd!", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("a\r\nb\nc\r\n")]
    [InlineData("plain\n")]
    public void WritesNothingWhenTheTextDidNotChange(string text)
    {
        var path = folder.Write("a.txt", text);
        var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, stamp);
        var document = folder.Open("a.txt");

        var result = document.Save();

        Assert.True(result.Succeeded);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void WritesNothingWhenAnEditWasUndoneBackToTheSavedText()
    {
        var path = folder.Write("a.txt", "a\r\nb\nc\r\n");
        var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, stamp);
        var document = folder.Open("a.txt");
        TestFolder.TypeAtEnd(document, "X");

        folder.History.Undo();
        var result = document.Save();

        Assert.False(document.IsDirty);
        Assert.True(result.Succeeded);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void OpensAFileThatIsNotUtf8ReadOnlyAndRefusesToSaveIt()
    {
        byte[] latin1 = [0x63, 0x61, 0x66, 0xE9];
        var path = folder.Write("a.txt", latin1);

        var document = folder.Open("a.txt");
        document.State.Type("x");
        var result = document.Save();

        Assert.Equal("café", document.State.Text);
        Assert.True(document.IsReadOnly);
        Assert.Contains("not valid UTF-8", document.ReadOnlyReason);
        Assert.True(document.State.Settings.ReadOnly);
        Assert.False(result.Succeeded);
        Assert.Equal(latin1, File.ReadAllBytes(path));
    }

    [Fact]
    public void RefusesEditsAndSavingWhenTheWorkspaceOpenedItReadOnly()
    {
        var path = folder.Write("a.txt", "kept");
        var document = folder.Open("a.txt", readOnly: true);

        document.State.Type("x");
        var result = document.Save();

        Assert.Equal("kept", document.State.Text);
        Assert.True(document.IsReadOnly);
        Assert.NotNull(document.ReadOnlyReason);
        Assert.False(document.IsDirty);
        Assert.False(result.Succeeded);
        Assert.Equal("kept", File.ReadAllText(path));
    }

    [Fact]
    public void ReportsAFailedWriteAndStaysDirty()
    {
        Directory.CreateDirectory(folder.PathOf("sub"));
        folder.Write("sub/a.txt", "a");
        var document = folder.Open("sub/a.txt");
        TestFolder.TypeAtEnd(document, "b");
        Directory.Delete(folder.PathOf("sub"), recursive: true);

        var result = document.Save();

        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Error!);
        Assert.True(document.IsDirty);
    }

    [Fact]
    public void ReportsTextTheEncodingCannotHoldAndLeavesTheFileAlone()
    {
        var path = folder.Write("a.txt", "a");
        var document = folder.Open("a.txt");
        document.State.ApplyEdits([new TextEdit(0, 0, "\uD800")]);

        var result = document.Save();

        Assert.False(result.Succeeded);
        Assert.Equal("a", File.ReadAllText(path));
        Assert.True(document.IsDirty);
    }

    [Fact]
    public void DescribesItselfToTheWorkspace()
    {
        folder.Write("Program.cs", "class A;");
        var document = folder.Open("Program.cs", id: "doc-1");

        Assert.Equal("doc-1", document.Id);
        Assert.Equal("gaya.text", document.Kind);
        Assert.Equal("Program.cs", document.Title);
        Assert.Equal(folder.PathOf("Program.cs"), document.SourcePath);
        Assert.Equal("csharp", document.LanguageId);
        Assert.NotNull(document.State.Language.Highlighter);
        Assert.Equal(1, folder.History.ClearCount);
    }

    [Fact]
    public void MovesTheCaretToAOneBasedPosition()
    {
        folder.Write("a.txt", "ab\ncd\nef");
        var document = folder.Open("a.txt");

        document.Reveal(2, 2);
        Assert.Equal(4, document.State.Document.Primary.Caret);

        document.Reveal(0, 0);
        Assert.Equal(0, document.State.Document.Primary.Caret);

        document.Reveal(99, 99);
        Assert.Equal(8, document.State.Document.Primary.Caret);
    }

    [Fact]
    public void FollowsTheIndentationSettings()
    {
        folder.Write("a.txt", "a");
        var document = folder.Open("a.txt");

        document.ApplyPreferences(new TextEditorPreferences { TabSize = 2, InsertSpaces = false });
        Assert.Equal(2, document.State.Settings.TabSize);
        Assert.False(document.State.Settings.InsertSpaces);

        document.ApplyPreferences(new TextEditorPreferences { TabSize = 99 });
        Assert.Equal(16, document.State.Settings.TabSize);
    }

    [Fact]
    public void FailsToOpenAFileThatDoesNotExist()
    {
        Assert.Throws<FileNotFoundException>(() => folder.Open("missing.txt"));
    }

    [Fact]
    public void AnnouncesAChangeOnlyWhenTheDirtyStateChanges()
    {
        folder.Write("a.txt", "a");
        var document = folder.Open("a.txt");
        var changes = 0;
        document.Changed += () => changes++;

        TestFolder.TypeAtEnd(document, "b");
        TestFolder.TypeAtEnd(document, "c");
        TestFolder.TypeAtEnd(document, "d");
        Assert.Equal(1, changes);

        document.Save();
        Assert.Equal(2, changes);
    }
}

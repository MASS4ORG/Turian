namespace Gaya.TextEditor.Tests;

/// <summary>What the status bar says about the active file, and the list of fixes another panel asks for.</summary>
public sealed class CaretStatusTests : IDisposable
{
    sealed class OneProblem : IDiagnosticsProvider
    {
        public Task<IReadOnlyList<TextDiagnostic>> GetDiagnosticsAsync(TextSnapshot snapshot,
            CancellationToken cancellation) => Task.FromResult<IReadOnlyList<TextDiagnostic>>(
            [new TextDiagnostic(4, 3, DiagnosticSeverity.Warning, "bad")]);
    }

    readonly TestFolder folder = new();

    public void Dispose() => folder.Dispose();

    static string Text(TextWorkspaceDocument document) =>
        string.Join(' ', CaretStatusItem.Describe(document).Select(static part => part.Text));

    [Fact]
    public void DescribesTheCaretAndTheFormatOfTheFile()
    {
        folder.Write("a.cs", "one\r\ntwo\r\n");
        var document = folder.Open("a.cs");
        document.Reveal(2, 3);
        Assert.Equal("2:3 C# CRLF UTF-8 Spaces 4", Text(document));

        document.State.Type("é");
        Assert.True(document.Save().Succeeded);
        document.ApplyPreferences(new TextEditorPreferences { InsertSpaces = false, TabSize = 2 });
        Assert.Equal("2:4 C# CRLF UTF-8 Tab 2", Text(document));
    }

    [Fact]
    public void LeavesOutAnUnknownLanguage()
    {
        folder.Write("a.txt", "one\n");
        Assert.Equal("1:1 LF UTF-8 Spaces 4", Text(folder.Open("a.txt")));
    }

    [Fact]
    public void ALineBreakAndAnEncodingCanBeChosenAndAreSaved()
    {
        var path = folder.Write("a.txt", "one\ntwo\n");
        var document = folder.Open("a.txt");

        document.SetLineBreak("\r\n");
        Assert.True(document.IsDirty);
        document.SetLineBreak("\n");
        Assert.False(document.IsDirty);

        document.SetLineBreak("\r\n");
        document.SetEncoding(TextFile.Formats[2]);
        Assert.True(document.Save().Succeeded);
        Assert.False(document.IsDirty);
        Assert.Equal([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("one\r\ntwo\r\n")], File.ReadAllBytes(path));
        Assert.Equal("1:1 CRLF UTF-16 LE Spaces 4", Text(document));
    }

    [Fact]
    public void AFileInAnotherEncodingIsEditableOnceUtf8IsChosen()
    {
        var path = folder.Write("a.txt", Encoding.Latin1.GetBytes("café"));
        var document = folder.Open("a.txt");
        Assert.True(document.IsReadOnly);

        document.SetEncoding(TextFile.Formats[0]);
        Assert.False(document.IsReadOnly);
        Assert.True(document.Save().Succeeded);
        Assert.Equal("café", File.ReadAllText(path));
    }

    [Fact]
    public void AReadOnlyFileKeepsItsFormat()
    {
        folder.Write("a.txt", "one\n");
        var document = folder.Open("a.txt", readOnly: true);
        document.SetLineBreak("\r\n");
        document.SetEncoding(TextFile.Formats[1]);
        Assert.False(document.IsDirty);
        Assert.Equal("1:1 LF UTF-8 Spaces 4", Text(document));
    }

    [Fact]
    public void AnEmptyFileTakesTheLineBreakAndEncodingOfTheSettings()
    {
        var path = folder.Write("a.txt", "");
        folder.Preferences.NewFileLineBreak = NewFileLineBreak.CarriageReturnLineFeed;
        folder.Preferences.NewFileEncoding = NewFileEncoding.Utf8Bom;
        var document = folder.Open("a.txt");
        Assert.False(document.IsDirty);

        document.State.Type("a");
        document.State.Execute("newline");
        Assert.True(document.Save().Succeeded);
        Assert.Equal([0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\r', (byte)'\n'], File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("a\n  b\n    c\n  d\n", "Spaces 2")]
    [InlineData("a\n    b\n        c\n    d\n", "Spaces 4")]
    [InlineData("a\n\tb\n\t\tc\n", "Tab 4")]
    [InlineData("a\n/*\n * b\n * c\n */\n", "Spaces 4")]
    public void FollowsTheIndentationOfTheFile(string text, string shown)
    {
        folder.Write("a.txt", text);
        Assert.EndsWith(shown, Text(folder.Open("a.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertsTheExistingLinesAsOneUndoStep()
    {
        folder.Write("a.txt", "a\n    b\n\t  c\n\n");
        var document = folder.Open("a.txt");
        document.SetIndentation(spaces: false, size: 4);
        Assert.Equal("a\n    b\n\t  c\n\n", document.State.Text);

        document.ConvertIndentation();
        Assert.Equal("a\n\tb\n\t  c\n\n", document.State.Text);
        document.SetIndentation(spaces: true, size: 4);
        document.ConvertIndentation();
        Assert.Equal("a\n    b\n      c\n\n", document.State.Text);
        folder.History.Undo();
        folder.History.Undo();
        Assert.Equal("a\n    b\n\t  c\n\n", document.State.Text);
    }

    [Fact]
    public void WaitingFixesOpenOnceAProblemIsReportedAtTheCaret()
    {
        folder.Write("a.cs", "one two\n");
        var document = folder.Open("a.cs");
        document.Reveal(1, 5);
        document.ShowFixes();
        Assert.False(document.OpenWaitingFixes());

        document.State.Language = document.State.Language with { Diagnostics = new OneProblem() };
        Assert.True(SpinWait.SpinUntil(() =>
        {
            document.State.Update(100);
            return document.State.Diagnostics.Count > 0;
        }, TimeSpan.FromSeconds(10)));
        Assert.True(document.OpenWaitingFixes());
        Assert.False(document.OpenWaitingFixes());

        document.ShowFixes();
        document.Reveal(1, 1);
        Assert.False(document.OpenWaitingFixes());
        document.Reveal(1, 5);
        Assert.False(document.OpenWaitingFixes());
    }
}

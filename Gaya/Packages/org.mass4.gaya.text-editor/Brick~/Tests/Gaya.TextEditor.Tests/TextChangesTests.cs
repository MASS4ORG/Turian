namespace Gaya.TextEditor.Tests;

public sealed class TextChangesTests
{
    static TextChanges Create(string? before, string? staged, string after) => TextChanges.Create(Bytes(before),
        Bytes(staged), new TextFileContent(after, new UTF8Encoding(false), false, null));

    static byte[]? Bytes(string? text) => text is null ? null : Encoding.UTF8.GetBytes(text);

    static string? Stage(TextChanges changes, int hunk, bool stage) =>
        changes.Stage(changes.Hunks[hunk], stage) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    [Fact]
    public void StagesAndUnstagesOneChangeAndKeepsTheOthers()
    {
        const string before = "a\nb\nc\nd\ne\n";
        const string after = "A\nb\nc\nnew\nd\n";
        var changes = Create(before, "A\nb\nc\nd\ne\n", after);

        Assert.Equal([changes.Hunks[0]], changes.Staged);
        Assert.Equal("A\nb\nc\nnew\nd\ne\n", Stage(changes, 1, stage: true));
        Assert.Equal("A\nb\nc\nd\n", Stage(changes, 2, stage: true));
        Assert.Equal(before, Stage(changes, 0, stage: false));
    }

    [Fact]
    public void StagingReplacesAnOlderVersionOfTheSameChange()
    {
        var changes = Create("a\nb\n", "a\nhalf\n", "a\ndone\n");

        Assert.Empty(changes.Staged);
        Assert.Equal("a\ndone\n", Stage(changes, 0, stage: true));
    }

    [Fact]
    public void KeepsTheLineBreaksOfTheLinesThatStay()
    {
        var changes = Create("a\r\nb\nc\r\n", "a\r\nb\nc\r\n", "a\nb\nx\ny\n");

        Assert.Equal("a\r\nb\nx\r\ny\r\n", Stage(changes, 0, stage: true));
    }

    [Theory]
    [InlineData("a\nb", "a\nc", "a\nc")]
    [InlineData("a\nb", "a\nc\n", "a\nc\n")]
    [InlineData("a\nb\n", "a\nc", "a\nc")]
    [InlineData("a\nb", "a\nb\nc", "a\nb\nc")]
    [InlineData("a\nb", "a", "a")]
    [InlineData("a", "", "")]
    [InlineData("", "a\n", "a\n")]
    public void TheLastLineKeepsOrLosesItsLineBreakWithTheChange(
        string before, string after, string expected) =>
        Assert.Equal(expected, Stage(Create(before, before, after), 0, stage: true));

    [Fact]
    public void ANewFileIsStagedAsSavedAndLeavesTheStagingAreaWhole()
    {
        var changes = TextChanges.Create(null, null, new TextFileContent("a\r\nb", Encoding.Unicode, true, null));

        Assert.False(changes.HasBefore);
        Assert.Equal(TextFile.Encode("a\r\nb", Encoding.Unicode, hasBom: true),
            changes.Stage(changes.Hunks[0], stage: true));
        Assert.Null(Stage(Create(null, "a\n", "a\n"), 0, stage: false));
    }

    [Theory]
    [InlineData("a\nold\nb\n", "a\nnew\nb\n")]
    [InlineData("a\nb\n", "a\nnew\nb\n")]
    [InlineData("a\nold\nb\n", "a\nb\n")]
    [InlineData("old\n", "new\nmore\n")]
    [InlineData("a\nold", "a\nnew\nmore")]
    [InlineData("a\nold", "a")]
    [InlineData("a", "a\nnew")]
    [InlineData("old", "")]
    public void RestoringPutsTheOlderLinesBack(string before, string after)
    {
        var changes = Create(before, before, after);
        var state = new TextEditorState(after);

        state.ApplyEdits([changes.Restore(state.Document.Buffer, Assert.Single(changes.Hunks))]);

        Assert.Equal(before, state.Text);
    }

    [Fact]
    public void FindsTheChangeOnALine()
    {
        var changes = Create("a\nb\nc\n", null, "a\nx\ny\n");

        Assert.Equal(changes.Hunks[0], changes.At(2));
        Assert.Null(changes.At(0));
    }
}

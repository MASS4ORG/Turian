namespace Turian.Tests;

/// <summary>A table exported as CSV reads back with the same entries, including fields that need quoting.</summary>
public class LocalizationCsvTests
{
    /// <summary>Commas, quotes and line breaks inside a field survive the round trip.</summary>
    [Fact]
    public void WrittenTableReadsBack()
    {
        var table = new StringTable("de");
        table.Add(new StringTableEntry
        { Key = "greet", Source = "Hello, \"world\"", Translation = "Hallo,\nWelt", Note = "a note", State = "final" });
        table.Add(new StringTableEntry { Key = "bye", Source = "Bye" });

        var read = LocalizationExchange.ReadCsv(LocalizationExchange.WriteCsv(table), "de");

        Assert.True(read.TryGet("greet", out var greet));
        Assert.Equal(("Hello, \"world\"", "Hallo,\nWelt", "a note", "final"),
            (greet.Source, greet.Translation, greet.Note, greet.State));
        Assert.True(read.TryGet("bye", out var bye));
        Assert.Equal(("Bye", null, "new"), (bye.Source, bye.Translation, bye.State));
    }

    /// <summary>An empty document is rejected rather than read as an empty table.</summary>
    [Fact]
    public void RejectsAnEmptyDocument() =>
        Assert.Throws<InvalidDataException>(static () => LocalizationExchange.ReadCsv(string.Empty, "en"));
}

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

        var greet = read.Entries.Single(static entry => entry.Key == "greet");
        Assert.Equal(("Hello, \"world\"", "Hallo,\nWelt", "a note", "final"),
            (greet.Source, greet.Translation, greet.Note, greet.State));
        var bye = read.Entries.Single(static entry => entry.Key == "bye");
        Assert.Equal(("Bye", null, null, "new"), (bye.Source, bye.Translation, bye.Note, bye.State));
    }

    /// <summary>An intentionally empty translation stays distinct from an untranslated entry.</summary>
    [Fact]
    public void EmptyTranslationStaysDistinctFromAbsent()
    {
        var table = new StringTable("de");
        table.Add(new StringTableEntry { Key = "empty", Source = "Hi", Translation = string.Empty, Note = string.Empty });
        table.Add(new StringTableEntry { Key = "absent", Source = "Hi" });

        var read = LocalizationExchange.ReadCsv(LocalizationExchange.WriteCsv(table), "de");

        var empty = read.Entries.Single(static entry => entry.Key == "empty");
        Assert.Equal((string.Empty, string.Empty), (empty.Translation, empty.Note));
        Assert.Null(read.Entries.Single(static entry => entry.Key == "absent").Translation);
    }

    /// <summary>An empty document is rejected rather than read as an empty table.</summary>
    [Fact]
    public void RejectsAnEmptyDocument() =>
        Assert.Throws<InvalidDataException>(static () => LocalizationExchange.ReadCsv(string.Empty, "en"));
}

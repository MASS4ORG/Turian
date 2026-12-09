namespace Turian.Tests;

/// <summary>Tests for XLIFF import of string tables.</summary>
public class LocalizationExchangeXliffTests
{
    /// <summary>A table written as XLIFF reads back with the same entries.</summary>
    [Fact]
    public void WrittenTableReadsBack()
    {
        var table = new StringTable("pt-BR");
        table.Add(new StringTableEntry
        { Key = "menu.play", Source = "Play", Translation = "Jogar", Note = "Button", State = "final" });
        table.Add(new StringTableEntry { Key = "menu.quit", Source = "Quit" });

        var read = LocalizationExchange.ReadXliff(LocalizationExchange.WriteXliff(table));

        Assert.Equal("pt-BR", read.Locale);
        var play = read.Entries.Single(static entry => entry.Key == "menu.play");
        Assert.Equal(("Play", "Jogar", "Button", "final"), (play.Source, play.Translation, play.Note, play.State));
        var quit = read.Entries.Single(static entry => entry.Key == "menu.quit");
        Assert.Equal((null, "new"), (quit.Translation, quit.State));
    }

    /// <summary>Namespaced files, id-less units, empty targets and a source-only language all read.</summary>
    [Fact]
    public void ReadsNamespacedFileWithFallbacks()
    {
        const string xml = """
            <xliff xmlns="urn:oasis:names:tc:xliff:document:1.2" version="1.2">
              <file source-language="fr"><body>
                <trans-unit><source>Bonjour</source><target state="translated"></target></trans-unit>
              </body></file>
            </xliff>
            """;

        var read = LocalizationExchange.ReadXliff(xml);

        Assert.Equal("fr", read.Locale);
        var entry = read.Entries.Single(static entry => entry.Key == "Bonjour");
        Assert.Equal(string.Empty, entry.Translation);
        Assert.Equal("translated", entry.State);
    }

    /// <summary>An empty translation survives the round trip instead of collapsing to untranslated.</summary>
    [Fact]
    public void EmptyTranslationStaysDistinctFromAbsent()
    {
        var table = new StringTable("fr");
        table.Add(new StringTableEntry { Key = "empty", Source = "Hi", Translation = string.Empty });

        var read = LocalizationExchange.ReadXliff(LocalizationExchange.WriteXliff(table));

        Assert.Equal(string.Empty, read.Entries.Single().Translation);
    }

    /// <summary>A document without a file element is rejected.</summary>
    [Fact]
    public void MissingFileElementThrows() =>
        Assert.Throws<InvalidDataException>(static () => LocalizationExchange.ReadXliff("<xliff/>"));
}

namespace MASS4.Localization;

/// <summary>Lossless XLIFF 1.2 and RFC-4180 CSV interchange for string tables.</summary>
/// <remarks>
/// Imports map the interchange format onto a <see cref="StringTable"/>, so a translation agency can
/// hand back an XLIFF/CSV export and the editor re-imports it into the project's <c>.strings</c>
/// assets. Exports preserve key/source/translation and the translator note and state where the
/// format allows; plural variants are kept in the JSON tables and are not flattened, so an
/// interchange round-trip is expected to carry the singular form only.
/// </remarks>
public static class LocalizationExchange
{
    /// <summary>Parses an XLIFF 1.2 document into a table for its target language.</summary>
    /// <param name="xml">The XLIFF document text.</param>
    /// <returns>The parsed table.</returns>
    /// <exception cref="InvalidDataException">Raised when the document lacks a <c>file</c> element.</exception>
    public static StringTable ReadXliff(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);

        var root = XDocument.Parse(xml).Root ?? throw new InvalidDataException("XLIFF has no root element.");
        var file = root.Descendants().FirstOrDefault(static e => e.Name.LocalName == "file")
                   ?? throw new InvalidDataException("XLIFF has no file element.");
        var locale = (string?)file.Attribute("target-language") ?? (string?)file.Attribute("source-language") ?? "en";
        var table = new StringTable(locale);

        foreach (var unit in root.Descendants().Where(static e => e.Name.LocalName == "trans-unit"))
        {
            table.Add(ReadTransUnit(unit));
        }

        return table;
    }

    static StringTableEntry ReadTransUnit(XElement unit)
    {
        var source = Child(unit, "source")?.Value ?? string.Empty;
        var target = Child(unit, "target");

        return new StringTableEntry
        {
            Key = (string?)unit.Attribute("id") ?? source,
            Source = source,
            Translation = target?.Value is { Length: > 0 } translation ? translation : null,
            Note = Child(unit, "note")?.Value,
            State = (string?)target?.Attribute("state") ?? "new",
        };
    }

    // XLIFF files come with and without the urn:oasis namespace, so elements match by local name.
    static XElement? Child(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    /// <summary>Serializes a table as an XLIFF 1.2 document targeting its locale.</summary>
    /// <param name="table">The table to export.</param>
    /// <returns>The XLIFF document text.</returns>
    public static string WriteXliff(StringTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var file = new XElement("file",
            new XAttribute("source-language", "en"),
            new XAttribute("target-language", table.Locale),
            new XAttribute("datatype", "plaintext"),
            new XElement("body", table.Entries.Select(static entry =>
                new XElement("trans-unit",
                    new XAttribute("id", entry.Key),
                    new XElement("source", entry.Source),
                    entry.Translation is null
                        ? null
                        : new XElement("target", new XAttribute("state", entry.State), entry.Translation),
                    entry.Note is null ? null : new XElement("note", entry.Note)))));

        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("xliff", new XAttribute("version", "1.2"), file)).ToString();
    }

    /// <summary>Parses an RFC-4180 CSV document (key,source,translation,note,state) into a table.</summary>
    /// <param name="csv">The CSV text.</param>
    /// <param name="locale">The locale the rows belong to.</param>
    /// <returns>The parsed table.</returns>
    /// <exception cref="InvalidDataException">Raised when the CSV is empty.</exception>
    public static StringTable ReadCsv(string csv, string locale)
    {
        ArgumentNullException.ThrowIfNull(csv);

        var rows = ParseCsv(csv);
        if (rows.Count == 0)
        {
            throw new InvalidDataException("CSV is empty.");
        }

        var header = CsvHeader(rows[0]);
        var table = new StringTable(locale);

        if (header.TryGetValue("key", out var keyIndex))
        {
            AddCsvEntries(table, rows.Skip(1), header, keyIndex);
        }

        return table;
    }

    static Dictionary<string, int> CsvHeader(IReadOnlyList<string> values) => values
        .Select(static (value, index) => (value, index))
        .ToDictionary(static pair => pair.value, static pair => pair.index, StringComparer.OrdinalIgnoreCase);

    static void AddCsvEntries(StringTable table, IEnumerable<IReadOnlyList<string>> rows,
        IReadOnlyDictionary<string, int> header, int keyIndex)
    {
        foreach (var row in rows)
        {
            if (keyIndex < row.Count)
            {
                table.Add(ReadCsvEntry(row, header, keyIndex));
            }
        }
    }

    static StringTableEntry ReadCsvEntry(IReadOnlyList<string> row, IReadOnlyDictionary<string, int> header, int keyIndex)
    {
        var translation = Value(row, header, "translation");
        return new StringTableEntry
        {
            Key = row[keyIndex],
            Source = Value(row, header, "source"),
            Translation = translation.Length > 0 ? translation : null,
            Note = Value(row, header, "note"),
            State = Value(row, header, "state") is { Length: > 0 } state ? state : "new",
        };
    }

    /// <summary>Serializes a table as RFC-4180 CSV with a header row.</summary>
    /// <param name="table">The table to export.</param>
    /// <returns>The CSV text.</returns>
    public static string WriteCsv(StringTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var builder = new StringBuilder("key,source,translation,note,state\n");
        foreach (var entry in table.Entries)
        {
            builder.AppendJoin(',', new[]
            {
                entry.Key, entry.Source, entry.Translation ?? string.Empty, entry.Note ?? string.Empty, entry.State,
            }.Select(Escape)).Append('\n');
        }

        return builder.ToString();
    }

    static string Value(IReadOnlyList<string> row, IReadOnlyDictionary<string, int> header, string name) =>
        header.TryGetValue(name, out var index) && index < row.Count ? row[index] : string.Empty;

    static List<IReadOnlyList<string>> ParseCsv(string csv)
    {
        using var reader = new StringReader(csv);
        var rows = new List<IReadOnlyList<string>>();
        var fields = new List<string>();
        var value = new StringBuilder();
        var quoted = false;

        while (reader.Peek() >= 0)
        {
            var ch = (char)reader.Read();
            if (ReadCsvCharacter(ch, reader, fields, value, ref quoted))
            {
                AppendCsvRow(rows, fields);
            }
        }

        if (value.Length > 0 || fields.Count > 0)
        {
            fields.Add(value.ToString());
            rows.Add(fields.ToArray());
        }

        return rows;
    }

    static bool ReadCsvCharacter(char ch, StringReader reader, List<string> fields, StringBuilder value, ref bool quoted)
    {
        if (ch == '"')
        {
            return ReadCsvQuote(reader, value, ref quoted);
        }

        if (ch == ',' && !quoted)
        {
            return AddCsvField(fields, value);
        }

        return ReadCsvLineOrValue(ch, reader, fields, value, quoted);
    }

    static bool ReadCsvLineOrValue(char ch, StringReader reader, List<string> fields, StringBuilder value, bool quoted)
    {
        if ((ch == '\n' || ch == '\r') && !quoted)
        {
            return EndCsvRow(ch, reader, fields, value);
        }
        value.Append(ch);
        return false;
    }

    static void AppendCsvRow(List<IReadOnlyList<string>> rows, List<string> fields)
    {
        if (fields.Any(static field => field.Length > 0))
        {
            rows.Add(fields.ToArray());
        }
        fields.Clear();
    }

    static bool ReadCsvQuote(StringReader reader, StringBuilder value, ref bool quoted)
    {
        if (!quoted || reader.Peek() != '"')
        {
            quoted = !quoted;
            return false;
        }

        value.Append('"');
        reader.Read();
        return false;
    }

    static bool AddCsvField(List<string> fields, StringBuilder value)
    {
        fields.Add(value.ToString());
        value.Clear();
        return false;
    }

    static bool EndCsvRow(char ch, StringReader reader, List<string> fields, StringBuilder value)
    {
        if (ch == '\r' && reader.Peek() == '\n')
        {
            reader.Read();
        }

        fields.Add(value.ToString());
        value.Clear();
        return true;
    }

    static string Escape(string value) =>
        value.Contains(',', StringComparison.InvariantCulture) ||
        value.Contains('"', StringComparison.InvariantCulture) ||
        value.Contains('\n', StringComparison.InvariantCulture)
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
}

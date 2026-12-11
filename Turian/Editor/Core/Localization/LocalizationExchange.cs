using System.Xml.Linq;

namespace Turian.Editor.Core;

/// <summary>Lossless XLIFF 1.2 and RFC-4180 CSV interchange for string tables.</summary>
/// <remarks>
/// Imports map the interchange format onto a <see cref="StringTable"/>, so a translation agency can hand back an
/// XLIFF/CSV export and the editor re-imports it into the project's <c>.l10n.json</c> assets. Key, source, translation,
/// note and state round-trip, and an absent translation stays distinct from an intentionally empty one: XLIFF omits the
/// <c>target</c> element, and CSV leaves the field unquoted rather than writing <c>""</c>.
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
            Translation = target?.Value,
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

        var header = rows[0]
            .Select(static (value, index) => (value, index))
            .Where(static pair => pair.value is not null)
            .ToDictionary(static pair => pair.value!, static pair => pair.index, StringComparer.OrdinalIgnoreCase);
        var table = new StringTable(locale);

        if (header.TryGetValue("key", out var keyIndex))
        {
            foreach (var row in rows.Skip(1).Where(row => keyIndex < row.Count))
            {
                table.Add(ReadCsvEntry(row, header, keyIndex));
            }
        }

        return table;
    }

    static StringTableEntry ReadCsvEntry(IReadOnlyList<string?> row, Dictionary<string, int> header, int keyIndex) =>
        new()
        {
            Key = row[keyIndex] ?? string.Empty,
            Source = Value(row, header, "source") ?? string.Empty,
            Translation = Value(row, header, "translation"),
            Note = Value(row, header, "note"),
            State = Value(row, header, "state") is { Length: > 0 } state ? state : "new",
        };

    // An unquoted empty field is null; a quoted "" field is an empty string.
    static string? Value(IReadOnlyList<string?> row, Dictionary<string, int> header, string name) =>
        header.TryGetValue(name, out var index) && index < row.Count ? row[index] : null;

    /// <summary>Serializes a table as RFC-4180 CSV with a header row.</summary>
    /// <param name="table">The table to export.</param>
    /// <returns>The CSV text.</returns>
    public static string WriteCsv(StringTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var builder = new StringBuilder("key,source,translation,note,state\n");
        foreach (var entry in table.Entries)
        {
            builder.AppendJoin(',', new[] { entry.Key, entry.Source, entry.Translation, entry.Note, entry.State }
                .Select(Escape)).Append('\n');
        }

        return builder.ToString();
    }

    static string Escape(string? value) => value switch
    {
        null => string.Empty,
        "" => "\"\"",
        _ when value.AsSpan().ContainsAny(",\"\r\n") => $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"",
        _ => value,
    };

    static List<IReadOnlyList<string?>> ParseCsv(string csv)
    {
        var rows = new List<IReadOnlyList<string?>>();
        var fields = new List<string?>();
        var value = new StringBuilder();
        var inQuotes = false;
        var wasQuoted = false;

        for (var i = 0; i < csv.Length; i++)
        {
            var ch = csv[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < csv.Length && csv[i + 1] == '"')
                {
                    value.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                    wasQuoted = true;
                }
            }
            else if (!inQuotes && ch == ',')
            {
                EndField();
            }
            else if (!inQuotes && ch is '\n' or '\r')
            {
                i += ch == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n' ? 1 : 0;
                EndField();
                EndRow();
            }
            else
            {
                value.Append(ch);
            }
        }

        if (value.Length > 0 || fields.Count > 0 || wasQuoted)
        {
            EndField();
            EndRow();
        }

        return rows;

        void EndField()
        {
            fields.Add(value.Length > 0 || wasQuoted ? value.ToString() : null);
            value.Clear();
            wasQuoted = false;
        }

        // Blank lines are skipped.
        void EndRow()
        {
            if (fields.Any(static field => field is not null))
            {
                rows.Add(fields.ToArray());
            }

            fields.Clear();
        }
    }
}

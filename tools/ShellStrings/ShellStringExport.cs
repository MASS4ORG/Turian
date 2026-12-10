using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MASS4.Localization;

namespace Mass4.ShellStrings;

/// <summary>Builds the <c>.strings</c> table of a locale from the scanned sources and the form-label gaps.</summary>
static class ShellStringExport
{
    /// <summary>The state of an entry that cannot be translated at run time yet.</summary>
    public const string Unsupported = "unsupported";

    /// <summary>The folder, relative to the repository root, holding the embedded tables.</summary>
    public const string TableDirectory = "Turian/Editor/Gaya.Plugin/Localization";

    static readonly JsonSerializerOptions Escaping = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The path of a locale's embedded table.</summary>
    /// <param name="root">The repository root.</param>
    /// <param name="locale">A BCP-47 locale such as <c>pt-BR</c>.</param>
    public static string TablePath(string root, string locale) => Path.Combine(root, TableDirectory, $"{locale}.strings");

    /// <summary>
    /// One entry per extracted source, sorted by key: the existing translation, state and note when the table has them, else an
    /// untranslated entry. A form label the shell translates is a source; one it cannot translate, which no source
    /// covers, is an untranslated <see cref="Unsupported"/> entry.
    /// </summary>
    /// <param name="locale">The table's locale.</param>
    /// <param name="keys">The extracted English sources.</param>
    /// <param name="gaps">The shell-owned form labels without an explicit title.</param>
    /// <param name="existing">The locale's current table, or <c>null</c> for a new language.</param>
    /// <returns>The table.</returns>
    public static StringTable Build(string locale, IEnumerable<string> keys, IEnumerable<GapLabel> gaps, StringTable? existing)
    {
        var current = existing?.Entries.ToDictionary(static entry => entry.Key, StringComparer.Ordinal)
                      ?? new Dictionary<string, StringTableEntry>(StringComparer.Ordinal);
        var gapList = gaps.ToList();
        var sources = keys.Concat(gapList.Where(static gap => gap.Translated).Select(static gap => gap.Label)).ToHashSet(StringComparer.Ordinal);
        var entries = sources.Select(key => current.TryGetValue(key, out var found) && found.State != Unsupported
                ? found
                : new StringTableEntry { Key = key, Source = key })
            .Concat(gapList.Select(static gap => gap.Label).Where(label => !sources.Contains(label)).Distinct(StringComparer.Ordinal)
                .Select(static label => new StringTableEntry
                {
                    Key = label,
                    Source = label,
                    Translation = null,
                    State = Unsupported,
                    Note = FormLabelGaps.Note,
                }));

        var table = new StringTable(locale);
        foreach (var entry in entries.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
        {
            table.Add(entry);
        }

        return table;
    }

    /// <summary>Writes a table in the embedded tables' layout: one entry per line, <c>state</c> only when it is not the default.</summary>
    /// <param name="table">The table to write.</param>
    public static string ToJson(StringTable table)
    {
        var text = new StringBuilder();
        text.Append("{\n  \"locale\": ").Append(Quote(table.Locale)).Append(",\n  \"entries\": [\n");
        var lines = table.Entries.Select(static entry =>
        {
            var line = new StringBuilder("    { \"key\": ").Append(Quote(entry.Key)).Append(", \"source\": ").Append(Quote(entry.Source))
                .Append(", \"translation\": ").Append(entry.Translation is null ? "null" : Quote(entry.Translation));
            if (entry.Note is not null)
            {
                line.Append(", \"note\": ").Append(Quote(entry.Note));
            }

            if (entry.State != "new")
            {
                line.Append(", \"state\": ").Append(Quote(entry.State));
            }

            return line.Append(" }").ToString();
        });
        text.Append(string.Join(",\n", lines)).Append("\n  ]\n}\n");
        return text.ToString();
    }

    static string Quote(string value) => JsonSerializer.Serialize(value, Escaping);
}

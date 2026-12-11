using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MASS4.Localization;

namespace Mass4.ShellStrings;

/// <summary>Builds a <c>.l10n.json</c> table of a locale from scanned sources and form-label gaps.</summary>
static class ShellStringExport
{
    /// <summary>The version of the Turian localization table format.</summary>
    public const int FormatVersion = 1;

    /// <summary>The state of an entry that cannot be translated at run time yet.</summary>
    public const string Unsupported = "unsupported";

    /// <summary>The folder, relative to the repository root, holding the embedded tables.</summary>
    public const string TableDirectory = "Turian/Editor/Gaya.Plugin/Localization";

    static readonly JsonSerializerOptions Escaping = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The path of a locale's embedded table.</summary>
    /// <param name="root">The repository root.</param>
    /// <param name="locale">A BCP-47 locale such as <c>pt-BR</c>.</param>
    public static string TablePath(string root, string locale) => Path.Combine(root, TableDirectory, $"{locale}.l10n.json");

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

    /// <summary>Builds the English source table, carrying translator notes forward from existing locale tables.</summary>
    /// <param name="keys">The extracted English sources.</param>
    /// <param name="gaps">The shell-owned form labels without an explicit title.</param>
    /// <param name="contextTables">Existing translated tables that may hold translator notes.</param>
    /// <returns>A source table without translations.</returns>
    public static StringTable BuildTemplate(IEnumerable<string> keys, IEnumerable<GapLabel> gaps,
        IEnumerable<StringTable> contextTables)
    {
        var notes = contextTables.SelectMany(static table => table.Entries)
            .Where(static entry => entry.Note is not null)
            .GroupBy(static entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key,
                static group => string.Join('\n', group.Select(static entry => entry.Note).Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)), StringComparer.Ordinal);
        var generated = Build("en", keys, gaps, existing: null);
        var table = new StringTable("en");
        foreach (var entry in generated.Entries)
        {
            table.Add(entry with
            {
                Note = notes.TryGetValue(entry.Key, out var note) ? note : entry.Note,
            });
        }

        return table;
    }

    /// <summary>Writes a localized table in the embedded layout, including translation values.</summary>
    /// <param name="table">The table to write.</param>
    public static string ToJson(StringTable table) => WriteJson(table, includeTranslations: true);

    /// <summary>Writes a source template with keys, source text and notes, but without translation fields.</summary>
    /// <param name="table">The source table to write.</param>
    public static string ToTemplateJson(StringTable table) => WriteJson(table, includeTranslations: false);

    static string WriteJson(StringTable table, bool includeTranslations)
    {
        var text = new StringBuilder();
        text.Append("{\n    \"formatVersion\": ").Append(FormatVersion)
            .Append(",\n    \"locale\": ").Append(Quote(table.Locale)).Append(",\n    \"entries\": [\n");
        var lines = table.Entries.Select(entry =>
        {
            var properties = new List<string>
            {
                $"            \"key\": {Quote(entry.Key)}",
                $"            \"source\": {Quote(entry.Source)}",
            };
            if (includeTranslations)
            {
                properties.Add($"            \"translation\": {(entry.Translation is null ? "null" : Quote(entry.Translation))}");
            }

            if (entry.Note is not null)
            {
                properties.Add($"            \"note\": {Quote(entry.Note)}");
            }

            if (entry.State != "new")
            {
                properties.Add($"            \"state\": {Quote(entry.State)}");
            }

            return $"        {{\n{string.Join(",\n", properties)}\n        }}";
        });
        text.Append(string.Join(",\n", lines)).Append("\n    ]\n}\n");
        return text.ToString();
    }

    static string Quote(string value) => JsonSerializer.Serialize(value, Escaping);
}

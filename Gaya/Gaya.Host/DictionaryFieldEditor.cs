namespace Gaya.Host;

/// <summary>
/// The Settings panel's editor for text-to-text maps: a row per entry with its key, value and remove button, and a
/// button that adds one. Every edit writes a new dictionary; a row whose key is empty or taken stays on screen only.
/// </summary>
/// <param name="translate">Translates the buttons' names.</param>
sealed class DictionaryFieldEditor(Func<string, string> translate) : ISettingsFieldEditor
{
    sealed class Entry(string key, string value)
    {
        public string Key = key;
        public string Value = value;
    }

    readonly Dictionary<(string Page, string Member), List<Entry>> drafts = [];

    /// <inheritdoc />
    public float Rows => 1f;

    /// <summary>
    /// Takes in the stored value, replacing the rows only when it says something else than they do.
    /// </summary>
    /// <returns>How many rows the editor draws, the add button included.</returns>
    public int RowCount(string pageId, string member, object? value)
    {
        var stored = value as Dictionary<string, string> ?? [];
        var key = (pageId, member);
        if (!drafts.TryGetValue(key, out var entries) || !Same(Build(entries, stored.Comparer), stored))
        {
            drafts[key] = entries = [.. stored.Select(static pair => new Entry(pair.Key, pair.Value))];
        }

        return entries.Count + 1;
    }

    /// <inheritdoc />
    public void Draw(Gui gui, SettingsFieldContext field)
    {
        if (!drafts.TryGetValue((field.Page.Id, field.Member), out var entries))
        {
            return;
        }

        var theme = ThemeTokens.Current;
        var height = theme.Scale(theme.RowHeight);
        var edited = false;
        Entry? removed = null;
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            var id = $"{field.Id}/entry{index}";
            using (gui.Node(-1, height, id).ExpandWidth().Direction(Axis.Horizontal).Gap(4f).Enter())
            {
                edited |= gui.TextInput(ref entry.Key, id: id + "/key").ExpandWidth().Height(height).Changed;
                edited |= gui.TextInput(ref entry.Value, id: id + "/value").ExpandWidth().Height(height).Changed;
                if (gui.Button(((Content)gui.ResolveIcon(Icons.Close)).Labeled(translate(L("Remove"))),
                        id: id + "/remove").Width(height).Height(height).Clicked)
                {
                    removed = entry;
                }
            }
        }

        var add = gui.Button(((Content)gui.ResolveIcon(Icons.Add)).Labeled(translate(L("Add"))), id: field.Id + "/add")
            .Width(height).Height(height).Clicked;
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (removed is not null)
        {
            entries.Remove(removed);
        }

        if (edited || removed is not null)
        {
            Write(field, entries);
        }

        if (add)
        {
            entries.Add(new Entry(string.Empty, string.Empty));
        }

        if (add || removed is not null)
        {
            gui.RequestFrame();
        }
    }

    static void Write(SettingsFieldContext field, List<Entry> entries)
    {
        var stored = field.Value as Dictionary<string, string>;
        var next = Build(entries, stored?.Comparer);
        if (stored is null || !Same(next, stored))
        {
            field.SetValue(next);
        }
    }

    static Dictionary<string, string> Build(List<Entry> entries, IEqualityComparer<string>? comparer)
    {
        var result = new Dictionary<string, string>(comparer);
        foreach (var entry in entries.Where(static entry => !string.IsNullOrWhiteSpace(entry.Key)))
        {
            result.TryAdd(entry.Key, entry.Value);
        }

        return result;
    }

    static bool Same(Dictionary<string, string> first, Dictionary<string, string> second) =>
        first.Count == second.Count && first.All(pair =>
            second.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal));
}

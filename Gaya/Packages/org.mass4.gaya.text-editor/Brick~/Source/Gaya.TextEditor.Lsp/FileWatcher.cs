namespace Gaya.TextEditor.Lsp;

/// <summary>One watcher of a <c>workspace/didChangeWatchedFiles</c> registration: the files it names and the kinds of
/// change it wants (created 1, changed 2, deleted 4).</summary>
/// <param name="Glob">The files the watcher names.</param>
/// <param name="Kind">The kinds of change it wants, as the protocol's flags.</param>
sealed record FileWatcher(GlobPattern Glob, int Kind)
{
    const int AllKinds = 7;

    /// <summary>The watchers a registration's options list; one whose pattern is not a plain glob (a relative pattern
    /// the client did not offer) or cannot be compiled is left out.</summary>
    public static List<FileWatcher> Parse(JsonElement? options)
    {
        var watchers = new List<FileWatcher>();
        if (options is not { ValueKind: JsonValueKind.Object } holder
            || !holder.TryGetProperty("watchers", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return watchers;
        }

        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("globPattern", out var pattern) || pattern.ValueKind != JsonValueKind.String
                || GlobPattern.Parse(pattern.GetString()!, SourcePaths.Comparison == StringComparison.OrdinalIgnoreCase)
                    is not { } glob)
            {
                continue;
            }

            var kind = item.TryGetProperty("kind", out var flags) && flags.ValueKind == JsonValueKind.Number
                && flags.TryGetInt32(out var number)
                ? number
                : AllKinds;
            watchers.Add(new FileWatcher(glob, kind));
        }

        return watchers;
    }

    /// <summary>Whether the watcher wants to hear of a change of that kind to a file.</summary>
    public bool Wants(string path, FileChangeType type) => (Kind & (1 << ((int)type - 1))) != 0 && Glob.IsMatch(path);
}

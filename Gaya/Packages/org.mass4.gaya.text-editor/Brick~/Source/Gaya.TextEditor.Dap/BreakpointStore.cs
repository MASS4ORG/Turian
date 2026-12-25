namespace Gaya.TextEditor.Dap;

/// <summary>The source breakpoints of a workspace, independent of any debug session or window: the user edits them, a session
/// sends them to its adapter and records what the adapter made of them, and the host can save and restore them. Thread-safe.
/// Paths are made absolute and compared without regard to case on Windows.</summary>
public sealed partial class BreakpointStore
{
    internal static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    readonly Lock gate = new();
    readonly Dictionary<string, List<SourceBreakpoint>> byPath = new(PathComparer);
    int lastId;

    /// <summary>Raised, outside any lock and on the thread that changed the store, after every change.</summary>
    public event Action<BreakpointsChange>? Changed;

    /// <summary>The files that have at least one breakpoint.</summary>
    public IReadOnlyList<string> Paths
    {
        get
        {
            lock (gate)
            {
                return [.. byPath.Where(static entry => entry.Value.Count > 0).Select(static entry => entry.Value[0].Path)];
            }
        }
    }

    /// <summary>A copy of the breakpoints of a file, in line order.</summary>
    public IReadOnlyList<SourceBreakpoint> Get(string path)
    {
        var key = Normalize(path);
        lock (gate)
        {
            return byPath.TryGetValue(key, out var list) ? [.. list.OrderBy(static b => b.Line).ThenBy(static b => b.Id)] : [];
        }
    }

    /// <summary>A copy of every breakpoint, file by file.</summary>
    public IReadOnlyList<SourceBreakpoint> All()
    {
        lock (gate)
        {
            return [.. byPath.Values.SelectMany(static list => list)];
        }
    }

    /// <summary>The breakpoint with an id, or null when it is gone.</summary>
    public SourceBreakpoint? Find(int id)
    {
        lock (gate)
        {
            return byPath.Values.SelectMany(list => list).FirstOrDefault(b => b.Id == id);
        }
    }

    /// <summary>Adds a breakpoint, even where one is already, and returns it.</summary>
    public SourceBreakpoint Add(
        string path,
        int line,
        int? column = null,
        string? condition = null,
        string? hitCondition = null,
        string? logMessage = null,
        bool enabled = true)
    {
        var key = Normalize(path);
        SourceBreakpoint added;
        lock (gate)
        {
            var list = ListFor(key);
            added = new SourceBreakpoint(
                ++lastId, list.Count > 0 ? list[0].Path : key, line, column, condition, hitCondition, logMessage, enabled);
            list.Add(added);
        }
        Raise(BreakpointChangeKind.Edited, added.Path);
        return added;
    }

    /// <summary>Removes the breakpoints on a line when there are any, else adds one there; true when it added one.</summary>
    public bool Toggle(string path, int line)
    {
        var key = Normalize(path);
        string canonical;
        bool added;
        lock (gate)
        {
            var list = ListFor(key);
            canonical = list.Count > 0 ? list[0].Path : key;
            added = list.RemoveAll(b => b.Line == line) == 0;
            if (added)
            {
                list.Add(new SourceBreakpoint(++lastId, canonical, line));
            }
        }
        Raise(BreakpointChangeKind.Edited, canonical);
        return added;
    }

    /// <summary>Removes a breakpoint; false when it was already gone.</summary>
    public bool Remove(int id) => Mutate(id, static (list, index) => list.RemoveAt(index));

    /// <summary>Turns a breakpoint on or off; false when it is gone.</summary>
    public bool SetEnabled(int id, bool enabled) =>
        Mutate(id, (list, index) => list[index] = list[index] with { Enabled = enabled });

    /// <summary>Changes what a breakpoint stops on or logs; false when it is gone.</summary>
    public bool SetConditions(int id, string? condition, string? hitCondition, string? logMessage) =>
        Mutate(id, (list, index) =>
            list[index] = list[index] with { Condition = condition, HitCondition = hitCondition, LogMessage = logMessage });

    /// <summary>Removes every breakpoint.</summary>
    public void Clear()
    {
        string[] paths;
        lock (gate)
        {
            paths = [.. byPath.Values.Where(static list => list.Count > 0).Select(static list => list[0].Path)];
            byPath.Clear();
        }
        Raise(BreakpointChangeKind.Edited, paths);
    }

    /// <summary>Follows an edit that inserted <paramref name="delta"/> lines before <paramref name="fromLine"/>, or, when
    /// <paramref name="delta"/> is negative, deleted that many lines starting at it: later breakpoints move with their text
    /// and those on deleted lines go.</summary>
    public void Shift(string path, int fromLine, int delta)
    {
        if (delta == 0)
        {
            return;
        }
        var key = Normalize(path);
        string? canonical = null;
        lock (gate)
        {
            if (byPath.TryGetValue(key, out var list) && list.Count > 0)
            {
                canonical = list[0].Path;
                var deletedEnd = delta < 0 ? fromLine - delta : fromLine;
                list.RemoveAll(b => delta < 0 && b.Line >= fromLine && b.Line < deletedEnd);
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i].Line >= deletedEnd)
                    {
                        list[i] = list[i] with { Line = list[i].Line + delta, ActualLine = null };
                    }
                }
            }
        }
        if (canonical is not null)
        {
            Raise(BreakpointChangeKind.Edited, canonical);
        }
    }

    /// <summary>The full path, which is how the store tells files apart.</summary>
    public static string Normalize(string path) => Path.GetFullPath(path);

    List<SourceBreakpoint> ListFor(string key)
    {
        if (!byPath.TryGetValue(key, out var list))
        {
            byPath[key] = list = [];
        }
        return list;
    }

    bool Mutate(int id, Action<List<SourceBreakpoint>, int> change)
    {
        string? path = null;
        lock (gate)
        {
            foreach (var list in byPath.Values)
            {
                var index = list.FindIndex(b => b.Id == id);
                if (index >= 0)
                {
                    path = list[index].Path;
                    change(list, index);
                    break;
                }
            }
        }
        if (path is null)
        {
            return false;
        }
        Raise(BreakpointChangeKind.Edited, path);
        return true;
    }

    void Raise(BreakpointChangeKind kind, params string[] paths)
    {
        if (paths.Length > 0)
        {
            Changed?.Invoke(new BreakpointsChange(paths, kind));
        }
    }
}

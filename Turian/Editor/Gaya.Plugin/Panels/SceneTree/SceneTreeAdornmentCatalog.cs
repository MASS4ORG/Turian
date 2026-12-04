namespace Gaya.Plugin.Turian;

/// <summary>Provides optional scene hierarchy row presentation while a plugin is active.</summary>
public sealed class SceneTreeAdornmentCatalog
{
    readonly List<Entry> entries = [];
    int nextId;
    internal int Revision { get; private set; }
    internal event Action? Changed;

    /// <summary>Registers an adornment until the returned handle is disposed.</summary>
    public IDisposable Add(SceneTreeAdornment adornment)
    {
        ArgumentNullException.ThrowIfNull(adornment);
        if (!float.IsFinite(adornment.Width) || adornment.Width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(adornment));
        }
        var entry = new Entry($"addon-{nextId++}", adornment);
        entries.Add(entry);
        Revision++;
        Changed?.Invoke();
        return new Registration(() => { if (entries.Remove(entry)) { Revision++; Changed?.Invoke(); } });
    }

    internal IReadOnlyList<Entry> Entries => entries;
    internal sealed record Entry(string Id, SceneTreeAdornment Adornment);

    sealed class Registration(Action remove) : IDisposable
    {
        Action? remove = remove;
        public void Dispose() => Interlocked.Exchange(ref remove, null)?.Invoke();
    }
}

/// <summary>Supplies a row icon, color or interactive controls for a node.</summary>
public sealed class SceneTreeAdornment
{
    /// <summary>Draws optional icon content beside the node name.</summary>
    [UsedImplicitly]
    public Action<Gui, Node>? Icon { get; init; }
    /// <summary>Returns an optional color for the node name.</summary>
    [UsedImplicitly]
    public Func<Node, GuiColor?>? Color { get; init; }
    /// <summary>Draws optional interactive row controls.</summary>
    public Action<Gui, Node>? Controls { get; init; }
    /// <summary>Width in pixels reserved for this contribution's row content.</summary>
    public float Width { get; init; } = 24f;
}

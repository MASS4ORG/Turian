namespace Gaya.Host;

/// <summary>
/// An ordered set of definitions keyed by id: registering an id again replaces the definition in place, and a
/// registration removes only what it added. Safe to use from any thread; <see cref="Changed"/> is raised outside the lock.
/// </summary>
/// <typeparam name="T">The definition type.</typeparam>
public abstract class DefinitionCatalog<T> where T : class
{
    readonly Lock gate = new();
    readonly List<Entry> entries = [];

    /// <summary>Every registered definition, in registration order.</summary>
    public IReadOnlyList<T> All
    {
        get
        {
            lock (gate)
            {
                return [.. entries.Select(static entry => entry.Definition)];
            }
        }
    }

    /// <summary>Raised after a definition was added, replaced or removed.</summary>
    public event Action? Changed;

    /// <summary>Adds a definition; one with the same id is replaced.</summary>
    /// <param name="definition">The definition to add.</param>
    /// <returns>The registration; disposing it removes the definition unless a later registration replaced it.</returns>
    public IDisposable Register(T definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var id = IdOf(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var entry = new Entry(definition);
        lock (gate)
        {
            var index = entries.FindIndex(existing => IdOf(existing.Definition) == id);
            if (index >= 0)
            {
                entries[index] = entry;
            }
            else
            {
                entries.Add(entry);
            }
        }

        Changed?.Invoke();
        return new Registration(this, entry);
    }

    /// <summary>The id a definition is registered under.</summary>
    /// <param name="definition">The definition.</param>
    protected abstract string IdOf(T definition);

    /// <summary>The first definition, in registration order, that matches.</summary>
    /// <param name="predicate">What the definition must satisfy.</param>
    /// <returns>The definition, or null when none matches.</returns>
    protected T? First(Func<T, bool> predicate)
    {
        lock (gate)
        {
            return entries.Select(static entry => entry.Definition).FirstOrDefault(predicate);
        }
    }

    void Remove(Entry entry)
    {
        bool removed;
        lock (gate)
        {
            removed = entries.Remove(entry);
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }

    sealed class Entry(T definition)
    {
        public T Definition { get; } = definition;
    }

    sealed class Registration(DefinitionCatalog<T> owner, Entry entry) : IDisposable
    {
        public void Dispose() => owner.Remove(entry);
    }
}

/// <summary>The language servers bricks contributed, which the editor bricks that run them read.</summary>
public sealed class LanguageServerCatalog : DefinitionCatalog<LanguageServerDefinition>, ILanguageServerCatalog
{
    /// <inheritdoc />
    public LanguageServerDefinition? ForExtension(string extension)
    {
        var wanted = Normalize(extension);
        return wanted.Length == 0
            ? null
            : First(definition => definition.FileExtensions.Any(
                candidate => string.Equals(Normalize(candidate), wanted, StringComparison.OrdinalIgnoreCase)));
    }

    /// <inheritdoc />
    protected override string IdOf(LanguageServerDefinition definition) => definition.Id;

    static string Normalize(string extension)
    {
        var trimmed = extension?.Trim() ?? string.Empty;
        return trimmed.Length == 0 || trimmed[0] == '.' ? trimmed : "." + trimmed;
    }
}

/// <summary>The debug adapters bricks contributed, which the editor bricks that run them read.</summary>
public sealed class DebugAdapterCatalog : DefinitionCatalog<DebugAdapterDefinition>, IDebugAdapterCatalog
{
    /// <inheritdoc />
    public DebugAdapterDefinition? ForType(string type) =>
        First(definition => string.Equals(definition.Id, type, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public DebugAdapterDefinition? ForLanguage(string languageId) =>
        First(definition => definition.LanguageIds.Contains(languageId, StringComparer.OrdinalIgnoreCase));

    /// <inheritdoc />
    protected override string IdOf(DebugAdapterDefinition definition) => definition.Id;
}

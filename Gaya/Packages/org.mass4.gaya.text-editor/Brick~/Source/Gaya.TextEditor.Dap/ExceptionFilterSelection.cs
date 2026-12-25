namespace Gaya.TextEditor.Dap;

/// <summary>Which of the exception filters an adapter offers the user has turned on. Until the user chooses, the adapter's own
/// defaults apply; a choice outlives sessions and adapters, and filters an adapter does not offer are ignored. Thread-safe.</summary>
public sealed class ExceptionFilterSelection
{
    readonly Lock gate = new();
    List<DapExceptionBreakpointsFilter> available = [];
    HashSet<string>? chosen;

    /// <summary>Raised, outside any lock, when the offered filters or the selection changed.</summary>
    public event Action? Changed;

    /// <summary>The filters the current adapter offers.</summary>
    public IReadOnlyList<DapExceptionBreakpointsFilter> Available
    {
        get
        {
            lock (gate)
            {
                return [.. available];
            }
        }
    }

    /// <summary>The identifiers of the filters that are on, among those offered, in the adapter's order.</summary>
    public IReadOnlyList<string> Selected
    {
        get
        {
            lock (gate)
            {
                return SelectedLocked();
            }
        }
    }

    /// <summary>Replaces the offered filters, as when a session learns what its adapter can do.</summary>
    public void Offer(IEnumerable<DapExceptionBreakpointsFilter>? filters)
    {
        lock (gate)
        {
            available = [.. filters ?? []];
        }
        Changed?.Invoke();
    }

    /// <summary>Turns an offered filter on or off, which makes the selection the user's own; false for one not offered.</summary>
    public bool Set(string filter, bool on)
    {
        lock (gate)
        {
            if (!available.Any(offered => offered.Filter == filter))
            {
                return false;
            }
            chosen ??= [.. SelectedLocked()];
            var changed = on ? chosen.Add(filter) : chosen.Remove(filter);
            if (!changed)
            {
                return true;
            }
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>The user's choice as JSON for the host to keep; null while the user has not chosen.</summary>
    public string? Serialize()
    {
        lock (gate)
        {
            return chosen is null
                ? null
                : JsonSerializer.Serialize(
                    new ExceptionFilterDocument([.. chosen]), DebugPersistenceContext.Default.ExceptionFilterDocument);
        }
    }

    /// <summary>Takes a choice <see cref="Serialize"/> wrote, or forgets the choice for null.</summary>
    /// <exception cref="JsonException">The text is not such a document; the selection is left as it was.</exception>
    public void Load(string? json)
    {
        var document = json is null
            ? null
            : JsonSerializer.Deserialize(json, DebugPersistenceContext.Default.ExceptionFilterDocument)
                ?? throw new JsonException("The exception filter document is empty");
        lock (gate)
        {
            chosen = document?.Selected is { } selected ? [.. selected] : null;
        }
        Changed?.Invoke();
    }

    List<string> SelectedLocked() =>
    [
        .. available
            .Where(offered => chosen?.Contains(offered.Filter) ?? offered.Default == true)
            .Select(offered => offered.Filter),
    ];
}

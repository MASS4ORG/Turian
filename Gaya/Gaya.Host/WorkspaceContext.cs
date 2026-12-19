namespace Gaya.Host;

/// <summary>
/// The default <see cref="IWorkspaceContext"/>: it holds what the host last told it through
/// <see cref="Set"/> and raises <see cref="Changed"/> only when that differs from what it held.
/// </summary>
public sealed class WorkspaceContext : IWorkspaceContext, IWorkspaceContextWriter
{
    static readonly IReadOnlyDictionary<string, string> NoProperties = new Dictionary<string, string>();

    readonly Lock gate = new();
    string? rootPath;
    IReadOnlyDictionary<string, string> properties = NoProperties;

    /// <inheritdoc />
    public string? RootPath
    {
        get
        {
            lock (gate)
            {
                return rootPath;
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> Properties
    {
        get
        {
            lock (gate)
            {
                return properties;
            }
        }
    }

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public void Set(string? root, IReadOnlyDictionary<string, string> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);

        var copy = new Dictionary<string, string>(properties, StringComparer.Ordinal);
        lock (gate)
        {
            if (string.Equals(rootPath, root, StringComparison.Ordinal) && SameProperties(this.properties, copy))
            {
                return;
            }

            rootPath = root;
            this.properties = copy.AsReadOnly();
        }

        Changed?.Invoke();
    }

    static bool SameProperties(IReadOnlyDictionary<string, string> current, Dictionary<string, string> next) =>
        current.Count == next.Count
        && current.All(pair => next.TryGetValue(pair.Key, out var value)
                               && string.Equals(pair.Value, value, StringComparison.Ordinal));
}

namespace Gaya.Tests;

/// <summary>
/// A shell language service that records every English source it is asked for and answers from a fixed map, so a test can
/// prove which strings the host routed through it and which it left alone.
/// </summary>
/// <param name="translations">The translated text by English source; a source without an entry comes back unchanged.</param>
sealed class RecordingShell(IReadOnlyDictionary<string, string>? translations = null) : IShellLocalization
{
    readonly Lock gate = new();
    readonly List<string> sources = [];

    /// <summary>Every source asked for, in order, including repeats.</summary>
    public IReadOnlyList<string> Sources
    {
        get
        {
            lock (gate)
            {
                return [.. sources];
            }
        }
    }

    /// <inheritdoc />
    public event Action<string>? LocaleChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public string T(string source) => Translate(source);

    /// <inheritdoc />
    public string T(string source, params object?[] args) => $"{Translate(source)}|{string.Join('|', args)}";

    string Translate(string source)
    {
        lock (gate)
        {
            sources.Add(source);
        }

        return translations is not null && translations.TryGetValue(source, out var translated) ? translated : source;
    }
}

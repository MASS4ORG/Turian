namespace Gaya.TextEditor;

/// <summary>One place a request for references, implementations or definitions found.</summary>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Line">The 1-based line.</param>
/// <param name="Column">The 1-based column, counted in UTF-16 units.</param>
public sealed record ReferenceLocation(string Path, int Line, int Column);

/// <summary>The places found for one symbol, which the References panel lists.</summary>
/// <param name="Title">What was asked for, such as <c>References</c> or <c>Implementations</c>.</param>
/// <param name="Symbol">The text of the symbol the request started from, or empty.</param>
/// <param name="Locations">The places found, in any order.</param>
public sealed record ReferenceSet(string Title, string Symbol, IReadOnlyList<ReferenceLocation> Locations);

/// <summary>The result the References panel shows: whoever finds places publishes them here, from any thread.</summary>
public sealed class ReferenceResults
{
    volatile ReferenceSet? current;

    /// <summary>The latest published result, or null when there is none.</summary>
    public ReferenceSet? Current => current;

    /// <summary>Replaces the result with a new one.</summary>
    public void Show(ReferenceSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        current = set;
    }

    /// <summary>Forgets the result.</summary>
    public void Clear() => current = null;
}

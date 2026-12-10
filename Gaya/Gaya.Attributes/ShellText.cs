namespace Gaya;

/// <summary>The marker for shell text that is translated later, which the string export reads as one source of truth.</summary>
public static class ShellText
{
    /// <summary>
    /// Marks a literal that the shell translates later, at its draw site or host seam, and returns it unchanged.
    /// The export finds every marked literal, so no hand-kept list of such strings exists.
    /// </summary>
    /// <param name="source">The authored English text.</param>
    /// <returns><paramref name="source"/> itself.</returns>
    public static string L(string source) => source;
}

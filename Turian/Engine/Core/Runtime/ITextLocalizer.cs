namespace Turian.Engine.Core;

/// <summary>
/// Translates authored text to the player's language. An optional localization package registers it; presentation
/// packages show the authored text when none is installed.
/// </summary>
public interface ITextLocalizer
{
    /// <summary>
    /// The text to show in the current locale, looked up on every call so a locale change needs no notification.
    /// </summary>
    /// <param name="key">The explicit key, or <c>null</c> to look the text up by <paramref name="source"/>.</param>
    /// <param name="source">The authored text, or <c>null</c> when only a key was authored.</param>
    /// <returns>The translation, else <paramref name="source"/>, else <paramref name="key"/>, else empty.</returns>
    string Localize(string? key, string? source);
}

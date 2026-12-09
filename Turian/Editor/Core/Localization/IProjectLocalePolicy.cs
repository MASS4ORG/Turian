namespace Turian.Editor.Core;

/// <summary>
/// Tells the Studio which locale a project's previews start in and how its locales fall back. A localization brick's
/// editor assembly implements it, so the editor needs no knowledge of how the project stores that choice.
/// </summary>
public interface IProjectLocalePolicy
{
    /// <summary>The locale a project starts in.</summary>
    /// <param name="settings">The project's settings.</param>
    /// <returns>A BCP-47 locale, or <c>null</c> when the project does not choose one.</returns>
    string? DefaultLocale(IAppSettings settings);

    /// <summary>The project's source locale, explicit fallback edges and fallback preset.</summary>
    /// <param name="settings">The project's settings.</param>
    /// <returns>The fallback options, or <c>null</c> to keep the editor's English source with standard truncation.</returns>
    LocaleFallbackOptions? Fallback(IAppSettings settings) => null;
}

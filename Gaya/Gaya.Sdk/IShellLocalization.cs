namespace Gaya.Sdk;

/// <summary>
/// Translates the workbench's own chrome — menu titles, panel titles — into whatever language a
/// plugin's shell language service is set to. The host draws this chrome without knowing which
/// plugin owns localization, so it depends on this interface rather than a concrete service; a host
/// with no such plugin resolves nothing and chrome stays in its authored language.
/// </summary>
public interface IShellLocalization
{
    /// <summary>The active BCP-47 locale, or English when the host has no locale selection.</summary>
    string ActiveLocale => "en";

    /// <summary>Translates a shell string by its authored English source, unchanged when untranslated.</summary>
    /// <param name="source">The authored English string.</param>
    string T(string source);

    /// <summary>
    /// Translates a shell string by its authored English source and fills its numbered arguments (<c>{0}</c>,
    /// <c>{1}</c>…). A service that understands ICU messages overrides this so a pattern such as
    /// <c>{0, plural, one {# Asset} other {# Assets}}</c> follows the active language's plural rules; the default
    /// only substitutes plain placeholders.
    /// </summary>
    /// <param name="source">The authored English pattern.</param>
    /// <param name="args">The values for <c>{0}</c>, <c>{1}</c> and so on.</param>
    string T(string source, params object?[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, T(source), args);

    /// <summary>Raised after the active shell language changes, so drawn chrome is not the concern.</summary>
    event Action<string>? LocaleChanged;
}

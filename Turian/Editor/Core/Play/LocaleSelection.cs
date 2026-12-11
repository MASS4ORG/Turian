namespace Turian.Editor.Core;

/// <summary>Switches the locale of a running game on behalf of the editor and the CLI.</summary>
public static class LocaleSelection
{
    /// <summary>Switches a locale context, warning and keeping the current locale when the tag is malformed.</summary>
    /// <param name="locale">The context to switch.</param>
    /// <param name="tag">The BCP-47 tag to switch to.</param>
    /// <param name="log">Where a rejected tag is reported.</param>
    /// <returns><c>true</c> when the active locale changed.</returns>
    public static bool TrySetLocale(ILocaleContext locale, string tag, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(locale);
        ArgumentNullException.ThrowIfNull(log);

        try
        {
            return locale.SetLocale(tag);
        }
        catch (ArgumentException ex)
        {
            log.LogWarning(ex, "Ignoring malformed locale {Locale}; keeping {Active}", tag, locale.ActiveLocale);
            return false;
        }
    }
}

namespace Gaya.TextEditor;

/// <summary>Provides local language features without requiring a server.</summary>
static class LocalLanguageServices
{
    /// <summary>Creates the services for a document's language.</summary>
    public static LanguageServices ForLanguage(string language)
    {
        var defaults = LanguageServices.ForLanguage(language);
        if (language is not ("json" or "xml" or "markdown"))
        {
            return defaults;
        }

        var provider = new LocalLanguageProvider(language);
        return defaults with
        {
            Diagnostics = language == "markdown" ? null : provider,
            Completion = provider,
            Hover = provider,
            Folding = provider,
            LineComment = null,
            Quotes = language == "json" ? ['"'] : defaults.Quotes,
        };
    }
}

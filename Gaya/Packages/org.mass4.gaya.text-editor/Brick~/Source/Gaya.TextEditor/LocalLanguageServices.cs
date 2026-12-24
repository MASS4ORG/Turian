namespace Gaya.TextEditor;

/// <summary>Provides local language features without requiring a server.</summary>
static class LocalLanguageServices
{
    /// <summary>Creates the services for a document's language.</summary>
    public static LanguageServices ForLanguage(string language)
    {
        var defaults = LanguageServices.ForLanguage(language);
        // The JSON parsing here already accepts comments and trailing commas.
        var local = language == "jsonc" ? "json" : language;
        if (local is not ("json" or "xml" or "markdown"))
        {
            return defaults;
        }

        var provider = new LocalLanguageProvider(local);
        return defaults with
        {
            Diagnostics = language == "markdown" ? null : provider,
            Completion = provider,
            Hover = provider,
            Folding = provider,
            LineComment = language == "jsonc" ? defaults.LineComment : null,
            Quotes = local == "json" ? ['"'] : defaults.Quotes,
        };
    }
}

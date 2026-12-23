namespace Gaya.TextEditor;

/// <summary>Parses the configured extension list and maps file extensions to the language ids of the editor.</summary>
static class TextLanguages
{
    /// <summary>The language id of a file whose extension has no language of its own.</summary>
    public const string PlainText = "plaintext";

    static readonly char[] Separators = [' ', ',', ';', '\t', '\r', '\n'];

    static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp",
        [".json"] = "json",
        [".md"] = "markdown",
        [".xml"] = "xml",
        [".csproj"] = "xml",
        [".props"] = "xml",
        [".targets"] = "xml",
        [".slnx"] = "xml",
        [".resx"] = "xml",
        [".axaml"] = "xml",
        [".ini"] = "ini",
        [".pss"] = "pss",
        [".js"] = "javascript",
        [".ts"] = "typescript",
        [".py"] = "python",
    };

    /// <summary>Splits an extension list at spaces, commas and semicolons into a case-insensitive set.</summary>
    /// <param name="extensions">The configured list; an entry without a leading dot gets one.</param>
    /// <returns>The extensions, each with its dot.</returns>
    public static HashSet<string> ParseExtensions(string? extensions)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in (extensions ?? string.Empty).Split(Separators,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            set.Add(entry[0] == '.' ? entry : "." + entry);
        }

        return set;
    }

    /// <summary>What a language is called, or null for plain text and languages without a name here.</summary>
    /// <param name="languageId">A language id.</param>
    public static string? NameOf(string languageId) => languageId switch
    {
        "csharp" => "C#",
        "json" => "JSON",
        "markdown" => "Markdown",
        "xml" => "XML",
        "ini" => "INI",
        "pss" => "PSS",
        "javascript" => "JavaScript",
        "typescript" => "TypeScript",
        "python" => "Python",
        _ => null,
    };

    /// <summary>The language id of a file, by its extension.</summary>
    /// <param name="path">The file's path or name.</param>
    /// <returns>The id, or <see cref="PlainText"/> when the extension has no language.</returns>
    public static string ForPath(string path) =>
        Languages.GetValueOrDefault(Path.GetExtension(path), PlainText);
}

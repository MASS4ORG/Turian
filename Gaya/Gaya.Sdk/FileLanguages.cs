namespace Gaya.Sdk;

/// <summary>
/// Maps file names to language ids, the identifiers VS Code uses and the text editor selects its syntax with, such as
/// <c>csharp</c> or <c>json</c>. File icon themes use the id to give every file of a language one icon.
/// </summary>
public static class FileLanguages
{
    /// <summary>The language id of a file whose name no rule recognizes.</summary>
    public const string PlainText = "plaintext";

    static readonly (string Language, string? Name, string Extensions, string Names)[] Table =
    [
        ("csharp", "C#", "cs csx", ""),
        ("json", "JSON", "json", "composer.lock"),
        ("jsonc", "JSON with Comments", "jsonc code-workspace", "tsconfig.json jsconfig.json"),
        ("xml", "XML", "xml xaml axaml csproj fsproj vbproj slnx props targets config resx xsd xsl xslt svg plist "
                + "nuspec manifest", ""),
        ("markdown", "Markdown", "md markdown mdx", ""),
        ("ini", "INI", "ini cfg conf properties editorconfig env", ".editorconfig .env"),
        ("toml", "TOML", "toml", "cargo.lock"),
        ("yaml", "YAML", "yml yaml", ""),
        ("pss", "PSS", "pss", ""),
        ("css", "CSS", "css", ""),
        ("scss", "SCSS", "scss", ""),
        ("less", "Less", "less", ""),
        ("html", "HTML", "html htm xhtml cshtml razor", ""),
        ("javascript", "JavaScript", "js mjs cjs jsx", ""),
        ("typescript", "TypeScript", "ts mts cts tsx", ""),
        ("python", "Python", "py pyw pyi", ""),
        ("shellscript", "Shell Script", "sh bash zsh fish ksh", ".bashrc .zshrc .profile"),
        ("powershell", "PowerShell", "ps1 psm1 psd1", ""),
        ("bat", "Batch", "bat cmd", ""),
        ("dockerfile", "Dockerfile", "dockerfile", "dockerfile"),
        ("makefile", "Makefile", "mk mak", "makefile gnumakefile"),
        ("c", "C", "c h", ""),
        ("cpp", "C++", "cpp cc cxx hpp hh hxx ipp inl", ""),
        ("rust", "Rust", "rs", ""),
        ("go", "Go", "go", ""),
        ("java", "Java", "java", ""),
        ("kotlin", "Kotlin", "kt kts", ""),
        ("swift", "Swift", "swift", ""),
        ("php", "PHP", "php", ""),
        ("ruby", "Ruby", "rb", "rakefile gemfile"),
        ("lua", "Lua", "lua", ""),
        ("sql", "SQL", "sql", ""),
        ("glsl", "GLSL", "glsl vert frag geom comp", ""),
        ("hlsl", "HLSL", "hlsl hlsli fx", ""),
        ("shaderlab", "ShaderLab", "shader cginc", ""),
        ("wgsl", "WGSL", "wgsl", ""),
        ("ignore", "Ignore", "gitignore gitattributes gitmodules dockerignore npmignore", ".gitignore .gitattributes"),
        ("log", "Log", "log", ""),
        (PlainText, null, "txt text sln", ""),
    ];

    static readonly Dictionary<string, string> ByExtension = Build(static row => row.Extensions);
    static readonly Dictionary<string, string> ByName = Build(static row => row.Names);

    /// <summary>The language of a file, from its exact name first and then its longest known extension.</summary>
    /// <param name="fileName">The file name, with or without a folder path; matched without regard to case.</param>
    /// <returns>The language id, or <c>null</c> when no rule recognizes the name.</returns>
    public static string? IdOf(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var name = Path.GetFileName(fileName);
        if (ByName.TryGetValue(name, out var byName))
        {
            return byName;
        }

        foreach (var suffix in FileIconResolver.Suffixes(name))
        {
            if (ByExtension.TryGetValue(suffix, out var language))
            {
                return language;
            }
        }
        return null;
    }

    /// <summary>What a language is called.</summary>
    /// <param name="languageId">A language id.</param>
    /// <returns>The name, or <c>null</c> for plain text and ids this table does not hold.</returns>
    public static string? NameOf(string languageId) =>
        Array.Find(Table, row => row.Language == languageId).Name;

    static Dictionary<string, string> Build(
        Func<(string Language, string? Name, string Extensions, string Names), string> keys)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Table)
        {
            foreach (var key in keys(row).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                map.TryAdd(key, row.Language);
            }
        }
        return map;
    }
}

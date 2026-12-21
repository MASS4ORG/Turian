namespace Gaya.Sdk;

/// <summary>
/// Maps file names to language ids, the identifiers VS Code uses and the text editor selects its syntax with, such as
/// <c>csharp</c> or <c>json</c>. File icon themes use the id to give every file of a language one icon.
/// </summary>
public static class FileLanguages
{
    /// <summary>The language id of a file whose name no rule recognizes.</summary>
    public const string PlainText = "plaintext";

    static readonly (string Language, string Extensions, string Names)[] Table =
    [
        ("csharp", "cs csx", ""),
        ("json", "json", "composer.lock"),
        ("jsonc", "jsonc code-workspace", "tsconfig.json jsconfig.json"),
        ("xml", "xml xaml axaml csproj fsproj vbproj sln slnx props targets config resx xsd xsl xslt svg plist "
                + "nuspec manifest", ""),
        ("markdown", "md markdown mdx", ""),
        ("ini", "ini cfg conf properties editorconfig", ".editorconfig"),
        ("toml", "toml", "cargo.lock"),
        ("yaml", "yml yaml", ""),
        ("pss", "pss", ""),
        ("css", "css", ""),
        ("scss", "scss", ""),
        ("less", "less", ""),
        ("html", "html htm xhtml cshtml razor", ""),
        ("javascript", "js mjs cjs jsx", ""),
        ("typescript", "ts mts cts tsx", ""),
        ("python", "py pyw pyi", ""),
        ("shellscript", "sh bash zsh fish ksh", ".bashrc .zshrc .profile"),
        ("powershell", "ps1 psm1 psd1", ""),
        ("bat", "bat cmd", ""),
        ("dockerfile", "dockerfile", "dockerfile"),
        ("makefile", "mk mak", "makefile gnumakefile"),
        ("c", "c h", ""),
        ("cpp", "cpp cc cxx hpp hh hxx ipp inl", ""),
        ("rust", "rs", ""),
        ("go", "go", ""),
        ("java", "java", ""),
        ("kotlin", "kt kts", ""),
        ("swift", "swift", ""),
        ("php", "php", ""),
        ("ruby", "rb", "rakefile gemfile"),
        ("lua", "lua", ""),
        ("sql", "sql", ""),
        ("glsl", "glsl vert frag geom comp", ""),
        ("hlsl", "hlsl hlsli fx", ""),
        ("shaderlab", "shader cginc", ""),
        ("wgsl", "wgsl", ""),
        ("ignore", "gitignore gitattributes gitmodules dockerignore npmignore", ".gitignore .gitattributes"),
        ("log", "log", ""),
        (PlainText, "txt text", ""),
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

    static Dictionary<string, string> Build(Func<(string Language, string Extensions, string Names), string> keys)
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

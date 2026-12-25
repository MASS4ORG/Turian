namespace Gaya.Tests;

/// <summary>Checks the VS Code style file icon lookup and the layering of associations.</summary>
public sealed class FileIconResolverTests
{
    static readonly FileIconAssociations Theme = FileIconAssociations.Parse("""
        {
          "file": "default.file",
          "folder": "default.folder",
          "folderExpanded": "default.folder-open",
          "rootFolder": "root.closed",
          "rootFolderExpanded": "root.open",
          "fileNames": { "Package.JSON": "name.package", "dockerfile": "name.docker" },
          "fileExtensions": { "ts": "ext.ts", "test.ts": "ext.test-ts", "d.ts": "ext.d-ts", "gitignore": "ext.git",
                              "cs": "ext.cs" },
          "languageIds": { "csharp": "lang.csharp", "json": "lang.json", "dockerfile": "lang.docker",
                           "shellscript": "lang.shell" },
          "folderNames": { "src": "folder.src", "Tests": "folder.tests" },
          "folderNamesExpanded": { "tests": "folder.tests-open" }
        }
        """);

    static FileIconResolver Resolver(FileIconAssociations? associations = null) => new(associations ?? Theme);

    /// <summary>An exact file name beats its extension and language, and names match without regard to case.</summary>
    [Theory]
    [InlineData("package.json", "name.package")]
    [InlineData("PACKAGE.JSON", "name.package")]
    [InlineData("src/Package.Json", "name.package")]
    [InlineData("Dockerfile", "name.docker")]
    public void FileNameBeatsExtensionAndLanguage(string file, string icon) =>
        Assert.Equal(icon, Resolver().ForFile(file));

    /// <summary>The longest matching suffix wins, so <c>test.ts</c> and <c>d.ts</c> beat <c>ts</c>.</summary>
    [Theory]
    [InlineData("a.ts", "ext.ts")]
    [InlineData("a.test.ts", "ext.test-ts")]
    [InlineData("a.TEST.TS", "ext.test-ts")]
    [InlineData("types.d.ts", "ext.d-ts")]
    [InlineData("a.b.c.ts", "ext.ts")]
    public void LongestExtensionWins(string file, string icon) => Assert.Equal(icon, Resolver().ForFile(file));

    /// <summary>A name starting with a dot has that name as its extension, as in VS Code.</summary>
    [Fact]
    public void LeadingDotCountsAsExtension() => Assert.Equal("ext.git", Resolver().ForFile(".gitignore"));

    /// <summary>An extension beats the language it implies.</summary>
    [Fact]
    public void ExtensionBeatsLanguage() => Assert.Equal("ext.cs", Resolver().ForFile("Program.cs"));

    /// <summary>A file without an extension rule falls to its language, from the table or the exact name.</summary>
    [Theory]
    [InlineData("data.json", "lang.json")]
    [InlineData("tsconfig.json", "lang.json")]
    [InlineData("build.SH", "lang.shell")]
    [InlineData("script.bash", "lang.shell")]
    public void LanguageBeatsDefault(string file, string icon)
    {
        var associations = new FileIconAssociations
        {
            File = "default.file",
            LanguageIds = new Dictionary<string, string>
            {
                ["json"] = "lang.json",
                ["jsonc"] = "lang.json",
                ["shellscript"] = "lang.shell",
            },
        };
        Assert.Equal(icon, Resolver(associations).ForFile(file));
    }

    /// <summary>A file no rule matches gets the theme's file icon, or the built-in one without a theme.</summary>
    [Fact]
    public void UnmatchedFileGetsDefault()
    {
        Assert.Equal("default.file", Resolver().ForFile("blob.xyz"));
        Assert.Equal("default.file", Resolver().ForFile("noextension"));
        Assert.Equal("default.file", Resolver().ForFile("trailingdot."));
        Assert.Equal(FileIconIds.File, Resolver(FileIconAssociations.Empty).ForFile("blob.xyz"));
    }

    /// <summary>The language table knows the editor's languages, exact names and case.</summary>
    [Theory]
    [InlineData("Program.CS", "csharp")]
    [InlineData("data.json", "json")]
    [InlineData("Game.csproj", "xml")]
    [InlineData("README.md", "markdown")]
    [InlineData("settings.ini", "ini")]
    [InlineData("look.pss", "pss")]
    [InlineData("a/b/script.py", "python")]
    [InlineData("Dockerfile", "dockerfile")]
    [InlineData("notes.txt", "plaintext")]
    [InlineData("blob.xyz", null)]
    public void LanguageTable(string file, string? language) => Assert.Equal(language, FileLanguages.IdOf(file));

    /// <summary>A folder name beats the default and matches without regard to case.</summary>
    [Theory]
    [InlineData("src", false, "folder.src")]
    [InlineData("SRC", true, "folder.src")]
    [InlineData("other", false, "default.folder")]
    [InlineData("other", true, "default.folder-open")]
    public void FolderNameBeatsDefault(string name, bool expanded, string icon) =>
        Assert.Equal(icon, Resolver().ForFolder(name, expanded));

    /// <summary>An open folder uses its expanded entry when there is one and its closed one otherwise.</summary>
    [Fact]
    public void ExpandedFolderPrefersExpandedEntry()
    {
        Assert.Equal("folder.tests", Resolver().ForFolder("tests"));
        Assert.Equal("folder.tests-open", Resolver().ForFolder("TESTS", expanded: true));
        Assert.Equal("folder.src", Resolver().ForFolder("src", expanded: true));
    }

    /// <summary>The root folder icon applies to the root only and below a name rule.</summary>
    [Fact]
    public void RootFolderComesAfterNameAndBeforeDefault()
    {
        Assert.Equal("root.closed", Resolver().ForFolder("anything", isRoot: true));
        Assert.Equal("root.open", Resolver().ForFolder("anything", expanded: true, isRoot: true));
        Assert.Equal("folder.src", Resolver().ForFolder("src", isRoot: true));
        Assert.Equal("default.folder", Resolver().ForFolder("anything"));
    }

    /// <summary>A root without an open icon uses its closed one, and without any uses the folder icons.</summary>
    [Fact]
    public void RootFolderFallsBack()
    {
        var closedOnly = new FileIconAssociations { RootFolder = "root.closed", Folder = "f", FolderExpanded = "fo" };
        Assert.Equal("root.closed", Resolver(closedOnly).ForFolder("x", expanded: true, isRoot: true));

        var none = new FileIconAssociations { Folder = "f", FolderExpanded = "fo" };
        Assert.Equal("fo", Resolver(none).ForFolder("x", expanded: true, isRoot: true));
        Assert.Equal("f", Resolver(none).ForFolder("x", expanded: false, isRoot: true));
    }

    /// <summary>Without a theme the folder defaults are the built-in closed and open folder ids.</summary>
    [Fact]
    public void EmptyAssociationsUseBuiltInFolderIds()
    {
        var resolver = Resolver(FileIconAssociations.Empty);
        Assert.Equal(FileIconIds.Folder, resolver.ForFolder("x"));
        Assert.Equal(FileIconIds.FolderOpen, resolver.ForFolder("x", expanded: true));
    }

    /// <summary>Overlaying replaces defaults and map entries and keeps what the layer above leaves out.</summary>
    [Fact]
    public void OverlayReplacesEntriesAndKeepsTheRest()
    {
        var above = new FileIconAssociations
        {
            File = "above.file",
            FileExtensions = new Dictionary<string, string> { ["TS"] = "above.ts" },
            FolderNames = new Dictionary<string, string> { ["tests"] = "above.tests" },
        };
        var combined = Resolver(Theme.Overlay(above));

        Assert.Equal("above.ts", combined.ForFile("a.ts"));
        Assert.Equal("ext.test-ts", combined.ForFile("a.test.ts"));
        Assert.Equal("above.file", combined.ForFile("blob.xyz"));
        Assert.Equal("name.package", combined.ForFile("package.json"));
        Assert.Equal("folder.src", combined.ForFolder("src"));
        Assert.Equal("default.folder-open", combined.ForFolder("other", expanded: true));
    }

    /// <summary>A closed-folder entry layered above wins in the open state over the theme's open entry.</summary>
    [Fact]
    public void OverlayFolderNameBeatsLowerExpandedEntry()
    {
        var above = new FileIconAssociations { FolderNames = new Dictionary<string, string> { ["tests"] = "mine" } };
        var combined = Resolver(Theme.Overlay(above));

        Assert.Equal("mine", combined.ForFolder("tests"));
        Assert.Equal("mine", combined.ForFolder("tests", expanded: true));
    }

    /// <summary>User maps accept the spellings people type: a leading dot or <c>*.</c>, case and padding.</summary>
    [Fact]
    public void FromMapsNormalizesKeys()
    {
        var associations = FileIconAssociations.FromMaps(
            new Dictionary<string, string> { [" Jenkinsfile "] = "mine.ci", ["empty"] = " " },
            new Dictionary<string, string> { ["*.Foo"] = "mine.foo", [".bar"] = "mine.bar", ["baz"] = "mine.baz" },
            new Dictionary<string, string> { ["Secrets"] = "mine.secret" });
        var resolver = Resolver(associations);

        Assert.Equal("mine.ci", resolver.ForFile("jenkinsfile"));
        Assert.Equal(FileIconIds.File, resolver.ForFile("empty"));
        Assert.Equal("mine.foo", resolver.ForFile("a.foo"));
        Assert.Equal("mine.bar", resolver.ForFile("a.BAR"));
        Assert.Equal("mine.baz", resolver.ForFile("a.baz"));
        Assert.Equal("mine.secret", resolver.ForFolder("secrets"));
    }

    /// <summary>Malformed association files are refused and unknown members are ignored.</summary>
    [Fact]
    public void ParseRejectsNonObjectsAndIgnoresUnknownMembers()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(static () => FileIconAssociations.Parse("[1]"));
        Assert.ThrowsAny<System.Text.Json.JsonException>(static () => FileIconAssociations.Parse("{"));
        var parsed = FileIconAssociations.Parse("""
            { "iconDefinitions": {}, "fileNames": { "a": 1, "b": "ok", "": "empty" }, "folder": 7, // note
              "fileExtensions": [] }
            """);
        Assert.Null(parsed.Folder);
        Assert.Equal(["b"], parsed.FileNames.Keys);
        Assert.Empty(parsed.FileExtensions);
    }
}

namespace Gaya.Tests;

/// <summary>Checks icon theme associations, their fallback, user themes and the user's overrides.</summary>
[Collection(SerialTests.Name)]
public sealed class FileIconThemeTests : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), $"gaya-file-icons-{Guid.NewGuid():N}");

    /// <summary>Creates an empty user themes folder.</summary>
    public FileIconThemeTests() => Directory.CreateDirectory(UserFolder);

    string UserFolder => Path.Combine(directory, "themes");

    /// <inheritdoc />
    public void Dispose()
    {
        ThemeTokens.Current = ThemeTokens.Default;
        Directory.Delete(directory, recursive: true);
    }

    /// <summary>The mono theme ships the associations and the color theme inherits them.</summary>
    [Fact]
    public void BuiltInThemesShareTheDefaultAssociations()
    {
        var themes = Service();
        var catalog = themes.Catalog;

        Assert.NotNull(catalog.LoadFileIcons(ThemeCatalog.FallbackIconTheme));
        Assert.Null(catalog.LoadFileIcons(ThemeCatalog.DefaultIconTheme));
        Assert.Equal(ThemeCatalog.DefaultIconTheme, themes.CommittedIconTheme);
        Assert.Equal("file.csharp", new FileIconResolver(themes.FileIcons).ForFile("Program.cs"));
        Assert.Equal("folder.git", new FileIconResolver(themes.FileIcons).ForFolder(".git"));
    }

    /// <summary>Every id the built-in associations name has an image icon rule in both built-in themes.</summary>
    [Theory]
    [InlineData("gaya.icons.mono")]
    [InlineData("gaya.icons.color")]
    public void EveryAssociatedIconIsDefined(string theme)
    {
        using var frame = new WorkbenchFrame();
        frame.Themes.ApplyIconTheme(theme);
        frame.Draw();
        var associations = frame.Themes.FileIcons;

        string?[] defaults = [associations.File, associations.Folder, associations.FolderExpanded,
            associations.RootFolder, associations.RootFolderExpanded];
        var ids = defaults.OfType<string>().Concat(new[]
            {
                associations.FileNames, associations.FileExtensions, associations.LanguageIds,
                associations.FolderNames, associations.FolderNamesExpanded,
            }.SelectMany(static map => map.Values)).Distinct().ToArray();

        Assert.True(ids.Length > 40);
        foreach (var id in ids)
        {
            Assert.True(frame.Gui.ResolveIcon(id) is { Kind: IconKind.Picture }, $"{theme} lacks {id}");
        }
    }

    /// <summary>The kinds of file and folder the explorer must show apart each get an icon of their own.</summary>
    [Theory]
    [InlineData("Program.cs", "file.csharp")]
    [InlineData("Game.csproj", "file.project")]
    [InlineData("Game.sln", "file.solution")]
    [InlineData("Game.slnx", "file.solution")]
    [InlineData("data.json", "file.json")]
    [InlineData("layout.xml", "file.xml")]
    [InlineData("README.md", "file.readme")]
    [InlineData("notes.md", "file.markdown")]
    [InlineData("notes.txt", "asset.text")]
    [InlineData("app.ini", "file.ini")]
    [InlineData("app.cfg", "file.ini")]
    [InlineData("ci.yml", "file.yaml")]
    [InlineData("ci.yaml", "file.yaml")]
    [InlineData("look.pss", "asset.style-sheet")]
    [InlineData("page.css", "file.css")]
    [InlineData("index.html", "file.html")]
    [InlineData("app.js", "file.javascript")]
    [InlineData("app.ts", "file.typescript")]
    [InlineData("tool.py", "file.python")]
    [InlineData("run.sh", "file.shell")]
    [InlineData("run.ps1", "file.powershell")]
    [InlineData("run.bat", "file.batch")]
    [InlineData("icon.png", "asset.image")]
    [InlineData("sound.wav", "file.audio")]
    [InlineData("clip.mp4", "file.video")]
    [InlineData("pack.zip", "file.archive")]
    [InlineData("font.ttf", "file.font")]
    [InlineData(".gitignore", "file.git")]
    [InlineData(".editorconfig", "file.editorconfig")]
    [InlineData("LICENSE", "file.license")]
    [InlineData("Dockerfile", "file.docker")]
    [InlineData("package.json", "file.npm")]
    [InlineData("global.json", "file.settings")]
    [InlineData("nuget.config", "file.nuget")]
    [InlineData("Directory.Build.props", "file.msbuild")]
    [InlineData("unknown.xyz", "asset.file")]
    public void DefaultsGiveDistinctIconsToCommonFiles(string file, string icon) =>
        Assert.Equal(icon, new FileIconResolver(Service().FileIcons).ForFile(file));

    /// <summary>Common folder names each get an icon, case-insensitively; plain folders get the folder icons.</summary>
    [Theory]
    [InlineData(".git", "folder.git")]
    [InlineData(".github", "folder.github")]
    [InlineData(".vscode", "folder.vscode")]
    [InlineData("src", "folder.src")]
    [InlineData("Source", "folder.src")]
    [InlineData("tests", "folder.tests")]
    [InlineData("Tests", "folder.tests")]
    [InlineData("docs", "folder.docs")]
    [InlineData("bin", "folder.build")]
    [InlineData("obj", "folder.build")]
    [InlineData("Assets", "folder.assets")]
    [InlineData("plain", "asset.folder")]
    public void DefaultsGiveIconsToCommonFolders(string folder, string icon) =>
        Assert.Equal(icon, new FileIconResolver(Service().FileIcons).ForFolder(folder));

    /// <summary>An open folder and the workspace root get their own icons.</summary>
    [Fact]
    public void DefaultsDistinguishOpenAndRootFolders()
    {
        var resolver = new FileIconResolver(Service().FileIcons);

        Assert.Equal("asset.folder-open", resolver.ForFolder("plain", expanded: true));
        Assert.Equal("folder.root", resolver.ForFolder("plain", expanded: true, isRoot: true));
        Assert.Equal("folder.src", resolver.ForFolder("src", expanded: true, isRoot: true));
    }

    /// <summary>A theme that declares no associations keeps the default ones.</summary>
    [Fact]
    public void ThemeWithoutAssociationsFallsBack()
    {
        File.WriteAllText(Path.Combine(UserFolder, "plain.pss"), """
            @const icon-theme-id = "test.plain";
            icon#asset\.folder { glyph = "F"; src = none; }
            """);
        var themes = Service();
        themes.ApplyIconTheme("test.plain");

        Assert.Equal("file.csharp", new FileIconResolver(themes.FileIcons).ForFile("a.cs"));
        Assert.Equal("asset.folder", new FileIconResolver(themes.FileIcons).ForFolder("any"));
    }

    /// <summary>A theme in the user's folder adds and overrides entries through its sibling JSON file.</summary>
    [Fact]
    public void UserThemeAddsAndOverridesAssociations()
    {
        File.WriteAllText(Path.Combine(UserFolder, "mine.pss"), """
            @const icon-theme-id = "test.mine";
            @const icon-associations = "mine.json";
            """);
        File.WriteAllText(Path.Combine(UserFolder, "mine.json"), """
            { "fileExtensions": { "cs": "mine.cs", "xyz": "mine.xyz" }, "folder": "mine.folder" }
            """);
        var themes = Service();
        themes.ApplyIconTheme("test.mine");
        var resolver = new FileIconResolver(themes.FileIcons);

        Assert.Equal("mine.cs", resolver.ForFile("a.cs"));
        Assert.Equal("mine.xyz", resolver.ForFile("a.xyz"));
        Assert.Equal("file.json", resolver.ForFile("a.json"));
        Assert.Equal("mine.folder", resolver.ForFolder("other"));
        Assert.Equal("folder.src", resolver.ForFolder("src"));
    }

    /// <summary>Unreadable, malformed and escaping association files are reported and skipped, never fatal.</summary>
    [Theory]
    [InlineData("missing.json", null)]
    [InlineData("broken.json", "{ nope")]
    [InlineData("../outside.json", "{ \"file\": \"x\" }")]
    public void BadAssociationFilesAreIgnored(string name, string? json)
    {
        if (json is not null)
        {
            File.WriteAllText(Path.Combine(UserFolder, Path.GetFileName(name)), json);
        }

        File.WriteAllText(Path.Combine(UserFolder, "bad.pss"), $"""
            @const icon-theme-id = "test.bad";
            @const icon-associations = "{name}";
            """);
        var themes = Service();

        Assert.Null(themes.Catalog.LoadFileIcons("test.bad"));
        themes.ApplyIconTheme("test.bad");
        Assert.Equal("file.csharp", new FileIconResolver(themes.FileIcons).ForFile("a.cs"));
    }

    /// <summary>A sheet registered from code has no file to name, so it keeps the default associations.</summary>
    [Fact]
    public void CodeThemeHasNoAssociationsFile()
    {
        var themes = Service();
        themes.Register(new ThemeSource("""
            @const icon-theme-id = "test.code";
            @const icon-associations = "code.json";
            """));

        Assert.Null(themes.Catalog.LoadFileIcons("test.code"));
        Assert.Null(themes.Catalog.LoadFileIcons("test.unknown"));
    }

    /// <summary>The user's overrides beat the theme's entries for the same name and extension.</summary>
    [Fact]
    public void UserOverridesBeatTheTheme()
    {
        var themes = Service();
        var settings = Settings();
        using var icons = new FileIconService(themes, settings);
        Assert.Equal("file.json", icons.ForFile("data.json"));

        Write(settings, FileIconSettings.FileExtensionsMember, SettingsScope.User, ("JSON", "my.json"));
        Write(settings, FileIconSettings.FileNamesMember, SettingsScope.User, ("package.json", "my.package"));
        Write(settings, FileIconSettings.FolderNamesMember, SettingsScope.User, ("src", "my.src"));

        Assert.Equal("my.json", icons.ForFile("data.json"));
        Assert.Equal("my.package", icons.ForFile("Package.json"));
        Assert.Equal("my.src", icons.ForFolder("src"));
        Assert.Equal("my.src", icons.ForFolder("src", expanded: true));
        Assert.Equal("file.csharp", icons.ForFile("a.cs"));
    }

    /// <summary>The version moves when an override or the icon theme changes, so caches can drop their ids.</summary>
    [Fact]
    public void VersionFollowsThemeAndOverrideChanges()
    {
        var themes = Service();
        var settings = Settings();
        using var icons = new FileIconService(themes, settings);
        var first = icons.Version;

        themes.ApplyIconTheme(ThemeCatalog.FallbackIconTheme);
        var second = icons.Version;
        Assert.NotEqual(first, second);

        Write(settings, FileIconSettings.FileNamesMember, SettingsScope.User, ("x", "y"));
        Assert.NotEqual(second, icons.Version);
    }
    /// <summary>The user and workspace scopes both apply, and the workspace wins for a name both define.</summary>
    [Fact]
    public void WorkspaceOverridesBeatUserOverrides()
    {
        var themes = Service();
        var settings = Settings();
        using var icons = new FileIconService(themes, settings);
        settings.BindWorkspace(Path.Combine(directory, "project"));

        Write(settings, FileIconSettings.FileExtensionsMember, SettingsScope.User,
            ("cs", "user.cs"), ("md", "user.md"));
        Write(settings, FileIconSettings.FileExtensionsMember, SettingsScope.Workspace, ("cs", "workspace.cs"));
        Write(settings, FileIconSettings.FolderNamesMember, SettingsScope.User, ("docs", "user.docs"));

        Assert.Equal("workspace.cs", icons.ForFile("a.cs"));
        Assert.Equal("user.md", icons.ForFile("a.md"));
        Assert.Equal("user.docs", icons.ForFolder("Docs"));
        Assert.Equal("file.json", icons.ForFile("a.json"));
    }
    /// <summary>The overrides are an ordinary settings page that the user and workspace scopes may hold.</summary>
    [Fact]
    public void OverridesPageIsLayered()
    {
        var settings = Settings();
        using var icons = new FileIconService(Service(), settings);

        var page = Assert.Single(settings.Pages, static page => page.Id == FileIconSettings.PageId);
        Assert.True(page.Allows(SettingsScope.User));
        Assert.True(page.Allows(SettingsScope.Workspace));
        Assert.False(page.Hidden);
    }

    ThemeService Service() =>
        new(NullLogger.Instance, new ThemeCatalog(NullLogger.Instance, UserFolder),
            Path.Combine(directory, "user.pss"));

    EditorSettings Settings() => new(NullLogger.Instance, Path.Combine(directory, "settings.json"),
        Path.Combine(directory, "studio.json"), Path.Combine(directory, "personal"));

    static void Write(EditorSettings settings, string member, SettingsScope scope,
        params (string Name, string Icon)[] entries) => Assert.True(settings.Write(FileIconSettings.PageId, member,
        scope, entries.ToDictionary(static entry => entry.Name, static entry => entry.Icon)).Succeeded);
}

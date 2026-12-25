namespace Turian.Tests;

/// <summary>The asset browser asks the file icon theme for folders and for files of kinds without an icon.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetBrowserFileIconTests
{
    static IFileIcons FakeIcons()
    {
        var icons = Substitute.For<IFileIcons>();
        icons.ForFolder(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns("test.folder");
        icons.ForFile(Arg.Any<string>()).Returns("test.file");
        return icons;
    }

    static string IconId(AssetBrowserHarness browser, AssetEntry entry, bool expanded = false) =>
        (string)browser.Invoke("IconIdFor", entry, expanded)!;

    /// <summary>Folders take the file icon theme's choice, with the open state and the root flag.</summary>
    [Fact]
    public void FoldersUseTheResolver()
    {
        var icons = FakeIcons();
        using var browser = new AssetBrowserHarness(fileIcons: icons);
        var folder = browser.Entry("Folder");

        Assert.Equal("test.folder", IconId(browser, folder));
        Assert.Equal("test.folder", IconId(browser, folder with { ParentPath = null }, expanded: true));
        icons.Received().ForFolder("Folder", false, false);
        icons.Received().ForFolder("Folder", true, true);
    }

    /// <summary>A file whose kind is unknown takes the resolver's icon by its file name.</summary>
    [Fact]
    public void UnknownKindsFallBackToTheResolver()
    {
        var icons = FakeIcons();
        using var browser = new AssetBrowserHarness(fileIcons: icons);
        var entry = browser.Entry("a.txt") with { AbsolutePath = Path.Combine(browser.Root, "Dockerfile") };

        Assert.Equal("test.file", IconId(browser, entry));
        icons.Received().ForFile("Dockerfile");
    }

    /// <summary>An asset type that names its own icon keeps it, and the resolver is not asked.</summary>
    [Theory]
    [InlineData("level.prefab", EditorIcons.Scene)]
    [InlineData("hero.material", EditorIcons.Material)]
    [InlineData("hero.png", EditorIcons.Image)]
    [InlineData("hero.fbx", EditorIcons.Model)]
    public void KindsWithTheirOwnIconKeepIt(string file, string expected)
    {
        var icons = FakeIcons();
        using var browser = new AssetBrowserHarness(fileIcons: icons);
        var entry = browser.Entry("a.txt") with { AbsolutePath = Path.Combine(browser.Root, file) };
        icons.ClearReceivedCalls();

        Assert.Equal(expected, IconId(browser, entry));
        icons.DidNotReceive().ForFile(Arg.Any<string>());
    }

    /// <summary>Text and script files take the theme's icon for their name, such as one for JSON or C#.</summary>
    [Theory]
    [InlineData("settings.json", "theme.json")]
    [InlineData("readme.md", "theme.markdown")]
    [InlineData("layout.xml", "theme.xml")]
    [InlineData("config.ini", "theme.ini")]
    [InlineData("Player.cs", "theme.csharp")]
    public void TextAndScriptKindsTakeTheThemedIcon(string file, string expected)
    {
        using var browser = new AssetBrowserHarness(fileIcons: ThemedIcons());
        var entry = browser.Entry("a.txt") with { AbsolutePath = Path.Combine(browser.Root, file) };

        Assert.Equal(expected, IconId(browser, entry));
    }

    /// <summary>A text or script file the theme only gives its default file icon keeps the kind's own icon.</summary>
    [Theory]
    [InlineData("notes.txt", EditorIcons.Text)]
    [InlineData("table.csv", EditorIcons.Text)]
    public void TextKindsKeepTheirIconWhenTheThemeHasOnlyTheDefault(string file, string expected)
    {
        using var browser = new AssetBrowserHarness(fileIcons: ThemedIcons());
        var entry = browser.Entry("a.txt") with { AbsolutePath = Path.Combine(browser.Root, file) };

        Assert.Equal(expected, IconId(browser, entry));
    }

    /// <summary>Text and script files keep the kind's icon when there is no file icon service.</summary>
    [Fact]
    public void TextKindsKeepTheirIconWithoutAService()
    {
        using var browser = new AssetBrowserHarness();
        var json = browser.Entry("a.txt") with { AbsolutePath = Path.Combine(browser.Root, "a.json") };
        var script = browser.Entry("a.txt") with { AbsolutePath = Path.Combine(browser.Root, "Player.cs") };

        Assert.Equal(EditorIcons.Text, IconId(browser, json));
        Assert.Equal(EditorIcons.Script, IconId(browser, script));
    }

    static IFileIcons ThemedIcons()
    {
        var themed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".json"] = "theme.json",
            [".md"] = "theme.markdown",
            [".xml"] = "theme.xml",
            [".ini"] = "theme.ini",
            [".cs"] = "theme.csharp",
        };
        var icons = Substitute.For<IFileIcons>();
        icons.ForFolder(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns("theme.folder");
        icons.ForFile(Arg.Any<string>()).Returns(call =>
            themed.GetValueOrDefault(Path.GetExtension(call.Arg<string>()), "theme.default"));
        return icons;
    }

    /// <summary>Without a file icon service the browser keeps the generic icons.</summary>
    [Fact]
    public void WithoutAServiceTheGenericIconsRemain()
    {
        using var browser = new AssetBrowserHarness();
        var unknown = browser.Entry("a.txt") with { AbsolutePath = Path.Combine(browser.Root, "blob.xyz") };

        Assert.Equal(EditorIcons.File, IconId(browser, unknown));
        Assert.Equal(Icons.AssetFolder, IconId(browser, browser.Entry("Folder")));
    }

    /// <summary>The tree draws a folder row with the resolver's choice for its expanded state.</summary>
    [Fact]
    public void TreeRowsAskForTheExpandedState()
    {
        var icons = FakeIcons();
        using var browser = new AssetBrowserHarness(AssetBrowserViewMode.Tree, fileIcons: icons);
        browser.State.SetExpanded(browser.Root, true);
        browser.State.SetExpanded(Path.Combine(browser.Root, "Folder"), true);
        browser.Frame();
        browser.Frame();

        icons.Received().ForFolder("Folder", true, false);
        icons.Received().ForFolder("Other", false, false);
    }

    /// <summary>An icon id the theme does not define still draws, as the generic icon of its kind.</summary>
    [Fact]
    public void UndefinedIconIdsDrawTheGenericIcon()
    {
        var icons = FakeIcons();
        using var browser = new AssetBrowserHarness(fileIcons: icons);
        var folder = browser.Entry("Folder");

        var exception = Record.Exception(() =>
            browser.Frame(gui => browser.Invoke("DrawAssetIcon", gui, folder, false, 48f)));
        Assert.Null(exception);
        icons.Received().ForFolder("Folder", false, false);
    }
}


namespace Gaya.Tests;

/// <summary>Checks that every built-in color theme colors the code editor and keeps selected tabs readable.</summary>
[Collection(SerialTests.Name)]
public sealed partial class CodeEditorThemeTests
{
    static readonly string[] Syntax =
        ["keyword", "type", "function", "string", "number", "comment", "preprocessor", "constant"];

    [GeneratedRegex(@"\$(?:editor|syntax)-[a-z-]+(?= =)")]
    private static partial Regex EditorTokens();

    /// <summary>Editor tokens come from the theme, match its kind and are readable on its editor background.</summary>
    [Theory]
    [MemberData(nameof(ThemeServiceTests.BuiltIns), MemberType = typeof(ThemeServiceTests))]
    public void EditorFollowsTheTheme(string name)
    {
        var (sheets, info) = Theme(name);
        var light = info.Kind == ThemeKind.Light;
        StyleSheetCollection fallback = [ExcaliburStyles.DefaultSheet];
        var tokens = fallback.Single().Variables.Keys.Select(static key => key[2..])
            .Where(static key => key.StartsWith("editor-", StringComparison.Ordinal)
                                 || key.StartsWith("syntax-", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(tokens);
        StyleSheetCollection own = [.. sheets.Skip(1)];
        foreach (var token in tokens)
        {
            var color = own.GetTokenColor(token);
            Assert.True(color is not null, $"${token} is not defined");
            if (light && (token.StartsWith("syntax-", StringComparison.Ordinal) || token == "editor-background"))
            {
                Assert.NotEqual(fallback.GetTokenColor(token), color);
            }
        }

        var background = sheets.GetTokenColor("editor-background")!.Value;
        Assert.Equal(light, ThemeVerifier.ContrastRatio(background, GuiColor.Black) > 10);
        Readable("editor-text", 4.5);
        Readable("editor-line-number", 2.4);
        foreach (var kind in Syntax)
        {
            Readable($"syntax-{kind}", kind == "comment" ? 2.4 : 3);
        }

        void Readable(string token, double minimum)
        {
            var ratio = ThemeVerifier.ContrastRatio(sheets.GetTokenColor(token)!.Value, background);
            Assert.True(ratio >= minimum, $"${token} has contrast {ratio:0.00}, below {minimum}");
        }
    }

    /// <summary>Text and close cross of a selected tab or row contrast with its accent fill.</summary>
    [Theory]
    [MemberData(nameof(ThemeServiceTests.BuiltIns), MemberType = typeof(ThemeServiceTests))]
    public void SelectedTabsAndRowsAreReadable(string name)
    {
        var (sheets, _) = Theme(name);
        var strip = new StyleTarget("tabstrip", null, []);
        var tab = new StyleTarget("tab", null, [], Modifiers: ["selected"], Ancestors: [strip]);
        Assert.Equal(sheets.GetTokenColor("ink-on-accent"),
            sheets.Resolve(new StyleTarget("tab-close", null, [], Ancestors: [tab, strip])).GetColor("color"));
        Assert.Equal(sheets.GetTokenColor("ink-on-accent"),
            sheets.Resolve(new StyleTarget("tree-detail", null, [],
                Ancestors: [new StyleTarget("tree-row", null, [], Modifiers: ["selected"])])).GetColor("color"));
        StyleTarget[] selected =
        [
            tab,
            tab with { Ancestors = [new StyleTarget("tabbar", null, [])] },
            new("tree-row", null, [], Modifiers: ["selected"]),
            new("option", null, [], Modifiers: ["selected"]),
        ];
        foreach (var target in selected)
        {
            var style = sheets.Resolve(target);
            var ratio = ThemeVerifier.ContrastRatio(style.GetColor("color")!.Value,
                style.GetColor("background-color")!.Value);
            Assert.True(ratio >= 4.5, $"selected {target.Type} has contrast {ratio:0.00}");
        }
    }

    static (StyleSheetCollection Sheets, ThemeInfo Info) Theme(string name)
    {
        var catalog = new ThemeCatalog(NullLogger.Instance,
            Path.Combine(Path.GetTempPath(), $"gaya-none-{Guid.NewGuid():N}"));
        var info = catalog.Find(name)!;
        return ([ExcaliburStyles.DefaultSheet, catalog.Load(info.Id)], info);
    }
}

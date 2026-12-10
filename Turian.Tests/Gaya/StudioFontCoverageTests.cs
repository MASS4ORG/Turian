using Mass4.FontSubset;

namespace Turian.Tests;

/// <summary>
/// Studio draws with the window's embedded Latin, icon and emoji faces plus the embedded CJK subset; these tests rebuild
/// that chain from the shipped resources, so a character no face covers fails here instead of drawing a missing-glyph box.
/// </summary>
public sealed class StudioFontCoverageTests
{
    const string Ja = "ja";
    const string ZhHans = "zh-Hans";

    // The assigned code points the pinned Noto Sans CJK JP has no glyph for (JIS X 0208 row 2, approximately equal).
    static readonly HashSet<int> KnownGaps = [0x2252];

    /// <summary>The lines of the localization audit: es, pt-BR, ja and zh-Hans.</summary>
    public static TheoryData<string> Samples() =>
    [
        "設定", "ファイルを開く", "プロジェクトを保存", "日本語（日本）", "「」、。…",
        "设置", "打开文件", "保存项目", "简体中文", "，。：“”",
        "ñ¿¡áéíóúü ç ã õ",
    ];

    static Stream Embedded(string name) => typeof(GuiWindow).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Missing font resource {name}");

    static Gui NewGui(bool withCjk)
    {
        var gui = new Gui();
        gui.ConfigureFonts(Font.FromStream(Embedded("Guinevere.font.ttf")), Font.FromStream(Embedded("Guinevere.icons.ttf")),
            Font.FromStream(Embedded("Guinevere.widget-icons.ttf")));
        if (withCjk)
        {
            new StudioFonts(gui).AddEmbeddedCjk();
        }

        return gui;
    }

    static float Width(Gui gui, string text) => gui.Fonts.ResolveRole(FontRole.Ui)!.MeasureText(text).Width;

    static IEnumerable<Rune> Visible(string text) => text.EnumerateRunes()
        .Where(static rune => !Rune.IsControl(rune) && rune.Value is not (>= 0xFE00 and <= 0xFE0F));

    static string Describe(IEnumerable<int> codepoints) =>
        string.Join(", ", codepoints.Order().Select(static code => $"U+{code:X4} '{char.ConvertFromUtf32(code)}'"));

    /// <summary>The faces in the order Guinevere consults them: UI text, registered fallbacks, icons, emoji.</summary>
    sealed class Chain : IDisposable
    {
        readonly SKFont roboto = Face("Guinevere.font.ttf");
        readonly SKFont cjk = new(SKTypeface.FromStream(StudioFonts.ReadEmbeddedCjk()));
        readonly SKFont icons = Face("Guinevere.widget-icons.ttf");
        readonly SKFont emoji = Face("Guinevere.icons.ttf");

        public bool Covers(int codepoint) =>
            LatinCovers(codepoint) || CjkCovers(codepoint) || icons.GetGlyph(codepoint) != 0 || emoji.GetGlyph(codepoint) != 0;

        public bool LatinCovers(int codepoint) => roboto.GetGlyph(codepoint) != 0;

        public bool CjkCovers(int codepoint) => cjk.GetGlyph(codepoint) != 0;

        public void Dispose()
        {
            foreach (var font in new[] { roboto, cjk, icons, emoji })
            {
                font.Typeface.Dispose();
                font.Dispose();
            }
        }

        static SKFont Face(string resource) => new(SKTypeface.FromStream(Embedded(resource)));
    }

    /// <summary>Each audit line resolves to a glyph in the chain, and what the Latin face lacks comes from the CJK subset.</summary>
    [Theory]
    [MemberData(nameof(Samples))]
    public void EverySampleResolvesToAGlyph(string sample)
    {
        using var chain = new Chain();
        var uncovered = Visible(sample).Select(static rune => rune.Value).Where(code => !chain.Covers(code)).ToArray();
        var fromCjk = Visible(sample).Select(static rune => rune.Value)
            .Where(code => !chain.LatinCovers(code) && !chain.CjkCovers(code)).ToArray();

        Assert.True(uncovered.Length == 0, $"No face draws {Describe(uncovered)} of \"{sample}\".");
        Assert.True(fromCjk.Length == 0, $"Neither Roboto nor the CJK subset draws {Describe(fromCjk)} of \"{sample}\".");
    }

    /// <summary>
    /// Every character of every embedded translation has a glyph, so a table with an uncovered character fails with its
    /// code points listed.
    /// </summary>
    [Fact]
    public void EveryTranslatedCharacterHasAGlyph()
    {
        using var chain = new Chain();
        var gaps = new List<string>();
        foreach (var table in StudioLocalizationTests.LoadTables())
        {
            var codes = table.Entries.Where(static entry => entry.Translation is not null)
                .SelectMany(static entry => Visible(entry.Translation!)).Select(static rune => rune.Value).Distinct()
                .Where(code => !chain.Covers(code)).ToArray();
            if (codes.Length > 0)
            {
                gaps.Add($"{table.Locale}: {Describe(codes)}");
            }
        }

        Assert.True(gaps.Count == 0, "No face draws these characters; extend the generated set or change the text:\n"
                                     + string.Join('\n', gaps));
    }

    /// <summary>The generated code point set holds every character a table writes, and the embedded subset maps the set.</summary>
    [Fact]
    public void GeneratedSetCoversTheTablesAndTheEmbeddedSubsetMapsIt()
    {
        var root = StudioLocalizationTests.RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var tables = Directory.GetFiles(Path.Combine(root, "Turian/Editor/Gaya.Plugin/Localization"), "*.strings");
        var set = CodepointSets.For([Ja, ZhHans], tables);

        var characters = StudioLocalizationTests.LoadTables().SelectMany(static table => table.Entries)
            .SelectMany(static entry => new[] { entry.Key, entry.Source, entry.Translation ?? string.Empty })
            .SelectMany(Visible).Select(static rune => rune.Value).Where(static code => code >= 0x80).Distinct().ToArray();
        Assert.True(characters.Length > 0, "The tables use no character outside ASCII, so the check proves nothing.");
        var absent = characters.Where(code => !set.Contains(code)).ToArray();
        Assert.True(absent.Length == 0, $"The generated set lacks {Describe(absent)}.");

        using var font = StudioFonts.ReadEmbeddedCjk();
        var mapped = CmapTable.Read(new Sfnt(font.ToArray()).Table("cmap"));
        var unmapped = set.Where(code => !mapped.ContainsKey(code) && !KnownGaps.Contains(code)
                                         && Rune.GetUnicodeCategory(new Rune(code)) != UnicodeCategory.OtherNotAssigned).ToArray();
        Assert.True(unmapped.Length == 0, $"The embedded subset lacks {Describe(unmapped)}.");
    }

    /// <summary>The sets come from the national standards through the code pages: kana, JIS and GB 2312 hanzi, punctuation.</summary>
    [Fact]
    public void StandardsProduceTheirCharacters()
    {
        var japanese = CodepointSets.Japanese();
        var chinese = CodepointSets.SimplifiedChinese();

        Assert.All("あカ設定開亜熙", character => Assert.Contains(character, japanese));
        Assert.All("设置打开文件简体这", character => Assert.Contains(character, chinese));
        Assert.InRange(japanese.Count, 6879, 7500);
        Assert.InRange(chinese.Count, 7400, 7800);
        Assert.Contains(0x3002, CodepointSets.Punctuation());
        Assert.Contains(0xFF08, CodepointSets.Punctuation());
        Assert.Throws<ArgumentException>(static () => CodepointSets.For(["ko"], []));
    }

    /// <summary>
    /// The seam puts the CJK family after Roboto, so layout draws a CJK string with the CJK face instead of Roboto's
    /// missing-glyph box, and leaves Latin text exactly as it was.
    /// </summary>
    [Fact]
    public void SeamResolvesCjkToTheCjkFaceAndKeepsLatinAsItWas()
    {
        using var cjk = SKTypeface.FromStream(StudioFonts.ReadEmbeddedCjk());
        using var reference = new SKFont(cjk, 12f);
        reference.MeasureText("設定打开文件", out var ink);
        var seamed = NewGui(true);
        var plain = NewGui(false);
        using var seamedFonts = seamed.Fonts;
        using var plainFonts = plain.Fonts;

        Assert.Equal(ink.Width, Width(seamed, "設定打开文件"), 0.01f);
        Assert.NotEqual(ink.Width, Width(plain, "設定打开文件"), 0.01f);
        Assert.Equal(Width(plain, "Hello ñ¿¡ ç"), Width(seamed, "Hello ñ¿¡ ç"), 0.001f);
        Assert.Equal("Roboto", seamed.Fonts.ResolveRole(FontRole.Ui)!.FamilyName);
        Assert.Equal(StudioFonts.CjkFamily, cjk.FamilyName);
    }

    /// <summary>A fallback keeps its place in bold text and is not added twice.</summary>
    [Fact]
    public void FallbackSurvivesBoldAndRepeatedRegistration()
    {
        var gui = NewGui(true);
        using var registry = gui.Fonts;
        var fonts = new StudioFonts(gui);
        using var data = StudioFonts.ReadEmbeddedCjk();
        fonts.AddFallback(StudioFonts.CjkFamily, data);

        var bold = gui.Fonts.Resolve("\"Roboto\", \"Studio CJK\"", 12f, weight: 700)!;
        Assert.True(bold.MeasureText("設定").Width > 0f);
        Assert.Throws<ArgumentException>(() => fonts.AddFallback("Bad\"Name", data));
        Assert.Throws<InvalidOperationException>(static () => new StudioFonts(new Gui()));
    }

    /// <summary>The Studio sources draw their disclosure arrows with icons, not with the glyphs ▸ and ▾ that no face carries.</summary>
    [Fact]
    public void NoTriangleGlyphsRemainInStudioSources()
    {
        var root = StudioLocalizationTests.RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var offenders = new[] { "Turian/Editor", "Gaya/Gaya.Host", "Gaya/Gaya.Packages.Editor" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            .Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                  && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(static path => File.ReadAllText(path).AsSpan().IndexOfAny('▸', '▾') >= 0)
            .Select(path => Path.GetRelativePath(root, path)).ToArray();

        Assert.True(offenders.Length == 0, $"Use Icons.CaretRight and Icons.CaretDown instead in: {string.Join(", ", offenders)}");
    }
}

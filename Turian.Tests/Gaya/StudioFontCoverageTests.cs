namespace Turian.Tests;

/// <summary>
/// Studio draws with the window's Latin, icon and emoji faces plus the built-in CJK font-pack brick; these tests rebuild
/// that chain from the shipped files, so a character no face covers fails here instead of drawing a missing-glyph box.
/// </summary>
public sealed class StudioFontCoverageTests
{
    const string Ja = "ja";
    const string ZhHans = "zh-Hans";

    /// <summary>The lines of the localization audit: es, pt-BR, ja and zh-Hans.</summary>
    public static TheoryData<string, string> Samples()
    {
        var data = new TheoryData<string, string>();
        data.Add(Ja, "設定");
        data.Add(Ja, "ファイルを開く");
        data.Add(Ja, "プロジェクトを保存");
        data.Add(Ja, "日本語（日本）");
        data.Add(Ja, "「」、。…");
        data.Add(ZhHans, "设置");
        data.Add(ZhHans, "打开文件");
        data.Add(ZhHans, "保存项目");
        data.Add(ZhHans, "简体中文");
        data.Add(ZhHans, "，。：“”");
        data.Add("pt-BR", "ñ¿¡áéíóúü ç ã õ");
        return data;
    }

    static Stream Embedded(string name) => typeof(GuiWindow).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Missing font resource {name}");

    static Gui NewGui(bool withCjk, string locale = Ja)
    {
        var gui = new Gui();
        gui.ConfigureFonts(Font.FromStream(Embedded("Guinevere.font.ttf")), Font.FromStream(Embedded("Guinevere.icons.ttf")),
            Font.FromStream(Embedded("Guinevere.widget-icons.ttf")));
        if (withCjk)
        {
            var fonts = new StudioFonts(gui);
            fonts.AddBuiltinCjk();
            fonts.SetLocale(locale);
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
        readonly SKFont japanese = new(SKTypeface.FromStream(StudioFonts.ReadBuiltinCjk(Ja)));
        readonly SKFont chinese = new(SKTypeface.FromStream(StudioFonts.ReadBuiltinCjk(ZhHans)));
        readonly SKFont icons = Face("Guinevere.widget-icons.ttf");
        readonly SKFont emoji = Face("Guinevere.icons.ttf");

        public bool Covers(int codepoint) => LatinCovers(codepoint) || JapaneseCovers(codepoint) || ChineseCovers(codepoint)
            || icons.GetGlyph(codepoint) != 0 || emoji.GetGlyph(codepoint) != 0;

        public bool LatinCovers(int codepoint) => roboto.GetGlyph(codepoint) != 0;

        public bool CjkCovers(int codepoint, string locale) => StudioFonts.FamilyForLocale(locale) == StudioFonts.SimplifiedChineseFamily
            ? ChineseCovers(codepoint)
            : JapaneseCovers(codepoint);

        public bool JapaneseCovers(int codepoint) => japanese.GetGlyph(codepoint) != 0;

        public bool ChineseCovers(int codepoint) => chinese.GetGlyph(codepoint) != 0;

        public void Dispose()
        {
            foreach (var font in new[] { roboto, japanese, chinese, icons, emoji })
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
    public void EverySampleResolvesToTheLocaleFace(string locale, string sample)
    {
        using var chain = new Chain();
        var uncovered = Visible(sample).Select(static rune => rune.Value).Where(code => !chain.Covers(code)).ToArray();
        var fromCjk = Visible(sample).Select(static rune => rune.Value)
            .Where(code => !chain.LatinCovers(code) && !chain.CjkCovers(code, locale)
                           && Rune.GetUnicodeCategory(new Rune(code)) is not (UnicodeCategory.ConnectorPunctuation
                               or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation
                               or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
                               or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation
                               or UnicodeCategory.SpaceSeparator)).ToArray();

        Assert.True(uncovered.Length == 0, $"No face draws {Describe(uncovered)} of \"{sample}\".");
        Assert.True(fromCjk.Length == 0, $"Neither Roboto nor the {locale} face draws {Describe(fromCjk)} of \"{sample}\".");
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

    /// <summary>Every translated CJK string uses glyphs from the locale-first regional font chain.</summary>
    [Fact]
    public void EveryTranslatedCjkStringHasLocaleGlyphs()
    {
        foreach (var (locale, face) in new[] { (Ja, StudioFonts.JapaneseFamily), (ZhHans, StudioFonts.SimplifiedChineseFamily) })
        {
            using var typeface = SKTypeface.FromStream(StudioFonts.ReadBuiltinCjk(locale));
            using var font = new SKFont(typeface);
            var fallbackLocale = locale == Ja ? ZhHans : Ja;
            using var fallbackTypeface = SKTypeface.FromStream(StudioFonts.ReadBuiltinCjk(fallbackLocale));
            using var fallbackFont = new SKFont(fallbackTypeface);
            var missing = StudioLocalizationTests.LoadTable(locale).Entries
                .Where(static entry => entry.Translation is not null)
                .SelectMany(static entry => Visible(entry.Translation!)).Where(static rune => IsCjk(rune.Value))
                .Select(static rune => rune.Value).Distinct()
                .Where(code => font.GetGlyph(code) == 0 && fallbackFont.GetGlyph(code) == 0).ToArray();

            Assert.True(missing.Length == 0, $"The {face} face lacks {Describe(missing)}.");
        }
    }

    /// <summary>The built-in package is discoverable as a Studio font pack and contains both regional faces.</summary>
    [Fact]
    public void BuiltinFontPackContainsRegionalFaces()
    {
        var root = StudioLocalizationTests.RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var package = Path.Combine(root, "Turian/Packages/org.mass4.turian.cjk-fonts");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(package, "package.json")));

        Assert.Equal("org.mass4.turian.cjk-fonts", manifest.RootElement.GetProperty("name").GetString());
        Assert.Contains("gaya:font-pack", manifest.RootElement.GetProperty("categories").EnumerateArray()
            .Select(static value => value.GetString()));
        Assert.True(File.Exists(Path.Combine(package, "Themes/studio-cjk-ja.otf")));
        Assert.True(File.Exists(Path.Combine(package, "Themes/studio-cjk-zh-Hans.otf")));
        Assert.True(File.Exists(Path.Combine(package, "LICENSE_OFL.txt")));
    }

    /// <summary>A missing built-in pack is reported to Studio without throwing during startup.</summary>
    [Fact]
    public void MissingBuiltinFontPackIsReportedWithoutThrowing()
    {
        var gui = new Gui();
        gui.ConfigureFonts(Font.FromStream(Embedded("Guinevere.font.ttf")), Font.FromStream(Embedded("Guinevere.icons.ttf")),
            Font.FromStream(Embedded("Guinevere.widget-icons.ttf")));
        using var fonts = new StudioFonts(gui);

        Assert.False(fonts.TryAddBuiltinCjk(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), out var problem));
        Assert.False(string.IsNullOrWhiteSpace(problem));
        Assert.Equal("Roboto", gui.Fonts.ResolveRole(FontRole.Ui)!.FamilyName);
        var missingGlyphWidth = Width(gui, "简");
        var reference = Font.FromStream(StudioFonts.ReadBuiltinCjk(ZhHans));
        Assert.NotEqual(reference.MeasureText("简").Width, missingGlyphWidth, 0.01f);

        var withPack = NewGui(true, ZhHans);
        using var withPackFonts = withPack.Fonts;
        Assert.Equal(reference.MeasureText("简").Width, Width(withPack, "简"), 0.01f);

        foreach (var resource in new[] { "Guinevere.font.ttf", "Guinevere.icons.ttf", "Guinevere.widget-icons.ttf" })
        {
            using var typeface = SKTypeface.FromStream(Embedded(resource));
            using var font = new SKFont(typeface);
            Assert.Equal(0, font.GetGlyph(0x65E5));
            Assert.Equal(0, font.GetGlyph(0x7B80));
        }
    }

    /// <summary>
    /// The seam puts the selected CJK family after Roboto, so layout uses that face instead of Roboto's
    /// missing-glyph box, and leaves Latin text exactly as it was.
    /// </summary>
    [Fact]
    public void SeamResolvesCjkToTheCjkFaceAndKeepsLatinAsItWas()
    {
        var reference = Font.FromStream(StudioFonts.ReadBuiltinCjk(Ja));
        var ink = reference.MeasureText("設定");
        var seamed = NewGui(true, Ja);
        var plain = NewGui(false);
        using var seamedFonts = seamed.Fonts;
        using var plainFonts = plain.Fonts;

        Assert.Equal(ink.W, Width(seamed, "設定"), 0.01f);
        Assert.NotEqual(ink.W, Width(plain, "設定"), 0.01f);
        Assert.Equal(Width(plain, "Hello ñ¿¡ ç"), Width(seamed, "Hello ñ¿¡ ç"), 0.001f);
        Assert.Equal("Roboto", seamed.Fonts.ResolveRole(FontRole.Ui)!.FamilyName);
        Assert.Equal(StudioFonts.JapaneseFamily, reference.FamilyName);

        var chineseReference = Font.FromStream(StudioFonts.ReadBuiltinCjk(ZhHans));
        var chineseInk = chineseReference.MeasureText("设置");
        var simplified = NewGui(true, ZhHans);
        using var simplifiedFonts = simplified.Fonts;
        Assert.Equal(chineseInk.W, Width(simplified, "设置"), 0.01f);
        Assert.Equal(StudioFonts.SimplifiedChineseFamily, chineseReference.FamilyName);
    }

    /// <summary>A fallback keeps its place in bold text and is not added twice.</summary>
    [Fact]
    public void FallbackSurvivesBoldAndRepeatedRegistration()
    {
        var gui = NewGui(true);
        using var registry = gui.Fonts;
        var fonts = new StudioFonts(gui);
        using var data = StudioFonts.ReadBuiltinCjk(Ja);
        fonts.AddFallback(StudioFonts.JapaneseFamily, data);

        var bold = gui.Fonts.Resolve($"\"Roboto\", \"{StudioFonts.JapaneseFamily}\"", 12f, weight: 700)!;
        Assert.True(bold.MeasureText("設定").Width > 0f);
        Assert.Throws<ArgumentException>(() => fonts.AddFallback("Bad\"Name", data));
        Assert.Throws<InvalidOperationException>(static () => new StudioFonts(new Gui()));
    }

    static bool IsCjk(int codepoint) => codepoint is >= 0x2E80 and <= 0x2FFF
        or >= 0x3000 and <= 0x30FF or >= 0x3100 and <= 0x31FF
        or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF
        or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF;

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

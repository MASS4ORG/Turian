namespace Turian.Tests;

/// <summary>The locale selects the matching regional family in Turian's built-in font pack.</summary>
public sealed class BuiltinCjkFontPackTests
{
    /// <summary>Japanese and Simplified Chinese use separate Noto regional faces.</summary>
    [Theory]
    [InlineData("ja", "Studio CJK Japanese", "studio-cjk-ja.otf")]
    [InlineData("zh-Hans", "Studio CJK Simplified", "studio-cjk-zh-Hans.otf")]
    public void LocaleSelectsItsRegionalFace(string locale, string expectedFamily, string file)
    {
        Assert.Equal(expectedFamily, StudioFonts.FamilyForLocale(locale));
        using var font = SKTypeface.FromStream(StudioFonts.ReadBuiltinCjk(locale));

        Assert.Equal(expectedFamily, font.FamilyName);
        Assert.True(File.Exists(Path.Combine(ProjectPackages.BuiltinDirectory,
            "org.mass4.turian.cjk-fonts", "Themes", file)));
    }

    /// <summary>A Simplified Chinese regional tag keeps the Simplified Chinese face.</summary>
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hans-CN")]
    public void SimplifiedChineseVariantsUseSimplifiedChineseFace(string locale) =>
        Assert.Equal(StudioFonts.SimplifiedChineseFamily, StudioFonts.FamilyForLocale(locale));
}

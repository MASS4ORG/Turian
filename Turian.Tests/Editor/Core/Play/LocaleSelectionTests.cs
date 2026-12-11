namespace Turian.Tests;

/// <summary>Tests that switching a game's locale survives a malformed tag.</summary>
public sealed class LocaleSelectionTests
{
    /// <summary>A malformed tag is reported and the current locale kept.</summary>
    [Theory]
    [InlineData("not a locale!")]
    [InlineData("")]
    public void TrySetLocale_KeepsTheCurrentLocaleOnAMalformedTag(string tag)
    {
        var service = new LocaleService("en");

        Assert.False(LocaleSelection.TrySetLocale(service, tag, NullLogger.Instance));
        Assert.Equal("en", service.ActiveLocale);
        Assert.True(LocaleSelection.TrySetLocale(service, "pt-BR", NullLogger.Instance));
    }
}

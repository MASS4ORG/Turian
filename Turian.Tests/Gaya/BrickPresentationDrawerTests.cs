namespace Turian.Tests;

/// <summary>Tests for which README links the brick presentation drawer may open.</summary>
public class BrickPresentationDrawerTests
{
    static Uri? WebUri(string link) =>
        (Uri?)typeof(global::Gaya.Plugin.Turian.BrickPresentationDrawer)
            .GetMethod("WebUri", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [link]);

    /// <summary>Only http and https addresses leave the studio; other schemes and plain text do not.</summary>
    [Theory]
    [InlineData("https://mass4.org/", true)]
    [InlineData("http://example.com/readme", true)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("mailto:user@example.com", false)]
    [InlineData("not a link", false)]
    public void WebUri_AcceptsOnlyHttpAndHttps(string link, bool accepted) =>
        Assert.Equal(accepted, WebUri(link) is not null);
}

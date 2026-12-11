using Turian.Editor.CLI;

namespace Turian.Tests;

/// <summary>Verifies the <c>x,y,z</c> camera position parsed from the screenshot command line.</summary>
public class ScreenshotOptionsTests
{
    /// <summary>Blank and whitespace-only input means no explicit position.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ParsePosition_BlankMeansNoPosition(string? value) =>
        Assert.Null(ScreenshotOptions.ParsePosition(value));

    /// <summary>Three comma-separated coordinates are parsed as a vector.</summary>
    [Fact]
    public void ParsePosition_ReadsThreeComponents() =>
        Assert.Equal(new Vector3(1.5f, -2f, 3f), ScreenshotOptions.ParsePosition(" 1.5 , -2,3 "));

    /// <summary>Malformed coordinates are rejected with a format error.</summary>
    [Theory]
    [InlineData("1,2")]
    [InlineData("1,2,3,4")]
    [InlineData("1,x,3")]
    [InlineData("1,2,y")]
    [InlineData("a,2,3")]
    [InlineData("1,2,z")]
    public void ParsePosition_RejectsMalformedValues(string value) =>
        Assert.Throws<FormatException>(() => ScreenshotOptions.ParsePosition(value));
}

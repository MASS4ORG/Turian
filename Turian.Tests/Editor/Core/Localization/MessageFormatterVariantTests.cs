namespace Turian.Tests;

/// <summary>Plural and select variants pick the matching branch, with nested braces kept inside it.</summary>
public class MessageFormatterVariantTests
{
    /// <summary>A plural picks its CLDR category, and <c>#</c> prints the count.</summary>
    [Theory]
    [InlineData(1, "1 item")]
    [InlineData(3, "3 items")]
    public void PluralPicksTheCategoryForTheCount(decimal count, string expected) =>
        Assert.Equal(expected, MessageFormatter.Format("{count, plural, one {# item} other {# items}}", count));

    /// <summary>A select picks the option named by its value, and only that option's text is kept.</summary>
    [Fact]
    public void SelectPicksTheNamedOption()
    {
        var values = new Dictionary<string, object?> { ["gender"] = "female" };

        Assert.Equal("She", MessageFormatter.Format("{gender, select, male {He} female {She} other {They}}", values: values));
    }

    /// <summary>A select value with no matching option falls back to the <c>other</c> branch.</summary>
    [Fact]
    public void SelectFallsBackToOther()
    {
        var values = new Dictionary<string, object?> { ["gender"] = "unknown" };

        Assert.Equal("They", MessageFormatter.Format("{gender, select, male {He} other {They}}", values: values));
    }
}

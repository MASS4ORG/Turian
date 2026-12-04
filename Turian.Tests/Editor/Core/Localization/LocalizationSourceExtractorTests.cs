namespace Turian.Tests;

/// <summary>The localization extractor finds the literal text passed to translation calls in source files.</summary>
public sealed class LocalizationSourceExtractorTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-localization-").FullName;

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>Each distinct literal from a translation call is returned once, sorted, across all files.</summary>
    [Fact]
    public void CollectsDistinctSortedLiteralsFromTranslationCalls()
    {
        var first = Path.Combine(root, "first.cs");
        var second = Path.Combine(root, "second.cs");
        File.WriteAllText(first, """
            var a = T("Hello");
            var b = TranslateSource("Bye there");
            """);
        File.WriteAllText(second, """
            var c = t("Hello");
            var d = T("");
            var e = Other("Ignored");
            """);

        var literals = LocalizationSourceExtractor.Extract([first, second]);

        Assert.Equal(new[] { "Bye there", "Hello" }, literals);
    }
}

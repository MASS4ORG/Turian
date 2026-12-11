namespace Turian.Tests;

/// <summary>
/// Each ICU <c>plural</c> and <c>selectordinal</c> pattern of a translation names only categories its language has, and
/// always the <c>other</c> fallback. The language's categories come from the localization library's
/// <c>PluralFormatter.PluralCategories</c>, read by reflection so the check runs once the library in use has it.
/// </summary>
public sealed class StudioPluralCategoryTests
{
    static readonly MethodInfo? Categories = typeof(StringTable).Assembly
        .GetType("MASS4.Localization.Formatting.Formatters.PluralFormatter")
        ?.GetMethod("PluralCategories", BindingFlags.Public | BindingFlags.Static);

    /// <summary>Every plural pattern of every embedded translation uses its language's categories, plus <c>=N</c>, and has <c>other</c>.</summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void TranslationsUseOnlyTheirLanguagesPluralCategories(string locale)
    {
        Assert.SkipWhen(Categories is null, "The localization library in use does not list plural categories yet.");
        var problems = StudioLocalizationTests.LoadTable(locale).Entries.Where(static entry => entry.Translation is not null)
            .SelectMany(entry => Problems(entry.Key, entry.Translation!, locale)).ToArray();

        Assert.True(problems.Length == 0, $"{locale}.l10n.json:\n{string.Join('\n', problems)}");
    }

    /// <summary>
    /// Every plural and ordinal pattern of the English sources, log templates included, names only English categories: a
    /// <c>many</c> branch in an English source would never be chosen, so it fails.
    /// </summary>
    [Fact]
    public void EnglishSourcesUseOnlyEnglishPluralCategories()
    {
        Assert.SkipWhen(Categories is null, "The localization library in use does not list plural categories yet.");
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");

        var problems = scan.Keys.SelectMany(static key => Problems(key, key, "en")).ToArray();

        Assert.True(problems.Length == 0, $"English sources:\n{string.Join('\n', problems)}");
    }

    /// <summary>A branch for a category the language lacks is flagged, for any language, plural or ordinal, and so is a missing <c>other</c>.</summary>
    [Fact]
    public void ACategoryTheLanguageLacksIsFlagged()
    {
        Assert.SkipWhen(Categories is null, "The localization library in use does not list plural categories yet.");

        Assert.Single(Problems("k", "{n, plural, one {a} many {b} other {c}}", "en"));
        Assert.Single(Problems("k", "{n, selectordinal, one {#st} few {#rd} many {#x} other {#th}}", "en"));
        Assert.Equal(2, Problems("k", "{n, plural, one {a} few {b}}", "en").Count);
        Assert.Empty(Problems("k", "{n, plural, =0 {none} one {a} many {b} other {c}}", "pt-BR"));
        Assert.Single(Problems("k", "{n, plural, one {a} few {b} other {c}}", "pt-BR"));
        Assert.Empty(Problems("k", "{n, plural, one {a} few {b} many {c} other {d}}", "ru"));
    }

    // Each selector of each plural pattern of a message that its language lacks, and each pattern without 'other'.
    static List<string> Problems(string key, string message, string locale)
    {
        var problems = new List<string>();
        foreach (var (kind, selectors) in PluralBlocks(message))
        {
            var allowed = CategoriesOf(locale, kind);
            problems.AddRange(selectors.Where(selector => !allowed.Contains(selector) && !IsExact(selector))
                .Select(selector => $"{key}: '{selector}' is not a {kind} category of {locale} ({string.Join(", ", allowed)})"));
            if (!selectors.Contains("other"))
            {
                problems.Add($"{key}: a {kind} pattern lacks 'other'");
            }
        }

        return problems;
    }

    /// <summary>The parser reads the selectors of nested and offset plural patterns, and of ordinal ones.</summary>
    [Fact]
    public void PluralBlocksListEverySelector()
    {
        var blocks = PluralBlocks("{0, plural, offset:1 =0 {none} one {# {1, select, a {x} other {y}}} other {#}} "
                                  + "{2, selectordinal, one {#st} two {#nd} other {#th}}").ToArray();

        Assert.Equal(["plural =0,one,other", "selectordinal one,two,other"],
            blocks.Select(static block => $"{block.Kind} {string.Join(',', block.Selectors)}"));
    }

    static string[] CategoriesOf(string locale, string kind)
    {
        var typeOfRule = Categories!.GetParameters()[1].ParameterType;
        var rule = kind == "plural" ? Activator.CreateInstance(typeOfRule) : Enum.Parse(typeOfRule, "Ordinal");
        return [.. (IEnumerable<string>)Categories.Invoke(null, [locale, rule])!];
    }

    static bool IsExact(string selector) => selector.Length > 1 && selector[0] == '=' && selector[1..].All(char.IsAsciiDigit);

    /// <summary>The kind and selectors of each <c>plural</c> or <c>selectordinal</c> argument of a message, nested ones included.</summary>
    static IEnumerable<(string Kind, List<string> Selectors)> PluralBlocks(string message)
    {
        for (var start = 0; start < message.Length; start++)
        {
            if (message[start] != '{' || Close(message, start) is not { } end)
            {
                continue;
            }

            var inner = message[(start + 1)..end];
            var parts = inner.Split(',', 3);
            if (parts.Length == 3 && parts[1].Trim() is "plural" or "selectordinal")
            {
                var selectors = new List<string>();
                var nested = new List<(string, List<string>)>();
                var rest = parts[2];
                var at = 0;
                while (at < rest.Length)
                {
                    while (at < rest.Length && char.IsWhiteSpace(rest[at]))
                    {
                        at++;
                    }

                    var selectorStart = at;
                    while (at < rest.Length && !char.IsWhiteSpace(rest[at]) && rest[at] != '{')
                    {
                        at++;
                    }

                    var selector = rest[selectorStart..at];
                    if (selector.StartsWith("offset:", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    while (at < rest.Length && char.IsWhiteSpace(rest[at]))
                    {
                        at++;
                    }

                    if (at >= rest.Length || rest[at] != '{' || Close(rest, at) is not { } close)
                    {
                        break;
                    }

                    selectors.Add(selector);
                    nested.AddRange(PluralBlocks(rest[(at + 1)..close]));
                    at = close + 1;
                }

                yield return (parts[1].Trim(), selectors);
                foreach (var block in nested)
                {
                    yield return block;
                }

                start = end;
            }

            // Arguments of other kinds are searched by moving on into their text.
        }
    }

    // The index of the brace closing the one at start, or null when it never closes.
    static int? Close(string text, int start)
    {
        var depth = 0;
        for (var index = start; index < text.Length; index++)
        {
            depth += text[index] switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth == 0)
            {
                return index;
            }
        }

        return null;
    }
}

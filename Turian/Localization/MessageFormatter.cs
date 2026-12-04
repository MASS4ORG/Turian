namespace MASS4.Localization;

/// <summary>
/// Formats the ICU MessageFormat subset a string table may use: plain <c>{name}</c> substitution, the
/// <c>#</c> plural placeholder, and <c>{name, plural, …}</c> / <c>{name, select, …}</c> blocks.
/// </summary>
/// <remarks>
/// Deliberately small — enough for a game's strings without pulling in a full ICU engine. Nested
/// blocks, <c>=N</c> exact matches and number/date skeletons are not supported; an unrecognised
/// construct is passed through verbatim rather than dropped, so a malformed string is visible in the
/// UI instead of silently losing text.
/// </remarks>
public static class MessageFormatter
{
    /// <summary>Formats a message with an optional plural count and named values.</summary>
    /// <param name="message">The raw message, possibly containing <c>{…}</c> blocks.</param>
    /// <param name="count">The count selecting a plural variant, or <c>null</c>.</param>
    /// <param name="locale">The locale whose plural rules apply.</param>
    /// <param name="values">Additional named substitutions, or <c>null</c>.</param>
    /// <returns>The formatted string.</returns>
    public static string Format(
        string message,
        decimal? count = null,
        string locale = "en",
        IReadOnlyDictionary<string, object?>? values = null)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        values ??= count is null
            ? EmptyValues
            : new Dictionary<string, object?> { ["count"] = count };

        return FormatRange(message, 0, message.Length, values, count, locale);
    }

    static readonly IReadOnlyDictionary<string, object?> EmptyValues =
        new Dictionary<string, object?>();

    static string FormatRange(
        string text,
        int start,
        int end,
        IReadOnlyDictionary<string, object?> values,
        decimal? pluralValue,
        string locale)
    {
        var result = new StringBuilder(end - start);

        for (var i = start; i < end;)
        {
            i = AppendAt(text, i, end, result, values, pluralValue, locale);
        }

        return result.ToString();
    }

    static int AppendAt(string text, int index, int end, StringBuilder result,
        IReadOnlyDictionary<string, object?> values, decimal? pluralValue, string locale)
    {
        if (text[index] != '{')
        {
            result.Append(text[index] == '#' && pluralValue is not null
                ? pluralValue.Value.ToString(CultureInfo.InvariantCulture)
                : text[index]);
            return index + 1;
        }

        var close = FindClose(text, index, end);
        if (close < 0)
        {
            result.Append(text[index]);
            return index + 1;
        }

        AppendExpression(text, index, close, result, values, pluralValue, locale);
        return close + 1;
    }

    static void AppendExpression(string text, int index, int close, StringBuilder result,
        IReadOnlyDictionary<string, object?> values, decimal? pluralValue, string locale)
    {
        var parts = text[(index + 1)..close].Split(',', 3, StringSplitOptions.TrimEntries);
        if (!TryAppendExpression(parts, result, values, pluralValue, locale))
        {
            result.Append(text[index..(close + 1)]);
        }
    }

    static bool TryAppendExpression(string[] parts, StringBuilder result,
        IReadOnlyDictionary<string, object?> values, decimal? pluralValue, string locale) => parts.Length switch
    {
        1 => AppendValue(parts[0], result, values),
        3 => AppendVariant(parts, result, values, pluralValue, locale),
        _ => false,
    };

    static bool AppendValue(string name, StringBuilder result, IReadOnlyDictionary<string, object?> values)
    {
        result.Append(values.TryGetValue(name, out var value) ? value : string.Empty);
        return true;
    }

    static bool AppendVariant(string[] parts, StringBuilder result,
        IReadOnlyDictionary<string, object?> values, decimal? pluralValue, string locale)
    {
        if (parts[1].Equals("plural", StringComparison.OrdinalIgnoreCase))
        {
            result.Append(SelectVariant(parts[0], parts[2], values, pluralValue, locale));
            return true;
        }

        if (parts[1].Equals("select", StringComparison.OrdinalIgnoreCase))
        {
            result.Append(SelectVariant(parts[0], parts[2], values, null, locale));
            return true;
        }

        return false;
    }

    static string SelectVariant(
        string name,
        string body,
        IReadOnlyDictionary<string, object?> values,
        decimal? pluralValue,
        string locale)
    {
        values.TryGetValue(name, out var raw);
        var number = ReadNumber(raw, pluralValue);
        var category = VariantCategory(locale, number, pluralValue);
        var wanted = raw?.ToString() ?? "other";

        var selected = FindSelectedVariant(body, wanted, category);

        return FormatRange(selected, 0, selected.Length, values, pluralValue ?? number, locale);
    }

    static decimal ReadNumber(object? raw, decimal? pluralValue) => pluralValue ??
        (decimal.TryParse(raw?.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0);

    // A select matches the raw option name; a plural matches its CLDR category (and then `other`).
    static string? VariantCategory(string locale, decimal number, decimal? pluralValue) => pluralValue is null
        ? null
        : CategoryName(PluralRules.GetCategory(locale, number));

    static string FindSelectedVariant(string body, string wanted, string? category) =>
        FindVariant(body, wanted) ?? (category is null ? null : FindVariant(body, category))
        ?? FindVariant(body, "other") ?? string.Empty;

    static string CategoryName(PluralCategory category) => category switch
    {
        PluralCategory.Zero => "zero",
        PluralCategory.One => "one",
        PluralCategory.Two => "two",
        PluralCategory.Few => "few",
        PluralCategory.Many => "many",
        _ => "other",
    };

    static string? FindVariant(string body, string name)
    {
        var marker = name + " {";
        var start = body.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var open = start + marker.Length - 1;
        var close = FindClose(body, open, body.Length);
        return close < 0 ? null : body[(open + 1)..close];
    }

    static int FindClose(string text, int open, int end)
    {
        var depth = 0;
        for (var i = open; i < end; i++)
        {
            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }
}

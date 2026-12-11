using System.Globalization;
using System.Text.RegularExpressions;

namespace Gaya.Packages.Editor;

/// <summary>
/// The shell language used when the host has no localization service: the authored English, with numbered arguments
/// filled in and the <c>one</c>/<c>other</c> plural messages the Bricks panel authors resolved for English.
/// </summary>
sealed partial class EnglishShell : IShellLocalization
{
    /// <summary>The shared instance.</summary>
    public static EnglishShell Instance { get; } = new();

    /// <inheritdoc />
    public event Action<string>? LocaleChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public string T(string source) => source;

    /// <inheritdoc />
    public string T(string source, params object?[] args)
    {
        if (args.Length == 0)
        {
            return source;
        }

        // shortcut: only `{n, plural, one {..} other {..}}` is resolved, which is all English needs; richer ICU needs a service.
        var plain = PluralMessage().Replace(source, match =>
        {
            var count = Convert.ToDecimal(args[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)],
                CultureInfo.InvariantCulture);
            var branch = count == 1 ? match.Groups[2].Value : match.Groups[3].Value;
            return branch.Replace("#", count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);
        });
        return string.Format(CultureInfo.CurrentCulture, plain, args);
    }

    [GeneratedRegex(@"\{(\d+),\s*plural,\s*one\s*\{([^{}]*)\}\s*other\s*\{([^{}]*)\}\s*\}")]
    private static partial Regex PluralMessage();
}

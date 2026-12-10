using System.Collections;
using System.Collections.ObjectModel;

namespace Gaya.Plugin.Turian;

/// <summary>
/// Detaches a logger event's message template and named values, so Output can translate the message when it draws
/// it without holding the objects the event was logged with.
/// </summary>
static class LogValueSnapshot
{
    const string originalFormat = "{OriginalFormat}";

    /// <summary>The snapshot of an event without values.</summary>
    internal static readonly IReadOnlyDictionary<string, object?> Empty =
        new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>());

    /// <summary>Reads the template and values a structured logger state carries.</summary>
    /// <param name="state">The state handed to <c>ILogger.Log</c>.</param>
    /// <param name="template">The original message template, or null when the state has none.</param>
    /// <returns>The named values, with primitives typed and everything else as text; empty without a template.</returns>
    internal static IReadOnlyDictionary<string, object?> Capture(object? state, out string? template)
    {
        template = null;
        if (state is not IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            return Empty;
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            if (pair.Key == originalFormat)
            {
                template = pair.Value as string;
            }
            else
            {
                _ = values.TryAdd(pair.Key, Detach(pair.Value));
            }
        }

        return template is null || values.Count == 0 ? Empty : new ReadOnlyDictionary<string, object?>(values);
    }

    static object? Detach(object? value) => value switch
    {
        null => "(null)",
        string or bool or char or byte or sbyte or short or ushort or int or uint or long or ulong or float or double
            or decimal or DateTime or DateTimeOffset => value,
        Enum => value.ToString(),
        IEnumerable items => string.Join(", ", items.Cast<object?>()
            .Select(static item => Convert.ToString(Detach(item), CultureInfo.InvariantCulture))),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };
}

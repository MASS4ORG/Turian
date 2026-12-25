namespace Gaya.Plugin.Turian;

/// <summary>Retains the origin of events, including calls through the shared ambient logger.</summary>
static class LogOrigin
{
    internal static LogLine Capture(LogLevel level, string message, string category, object? state,
        EventId eventId, Exception? exception, string suffix = "")
    {
        var caller = new StackTrace(true).GetFrames().FirstOrDefault(IsCaller);
        var internalMessage = IsInternal(category);
        if (category == "Turian" && caller is not null)
        {
            internalMessage = IsStudioAssembly(caller.GetMethod()!.DeclaringType!.Assembly);
        }

        var values = LogValueSnapshot.Capture(state, out var template);
        return new LogLine(level, DateTimeOffset.Now, message)
        {
            Template = template,
            Values = values,
            Suffix = suffix,
            Category = category,
            IsInternal = internalMessage,
            SourceFile = caller?.GetFileName(),
            SourceLine = caller?.GetFileLineNumber() ?? 0,
            EventId = eventId,
            Properties = Properties(state),
            ExceptionType = exception?.GetType().FullName,
            ExceptionMessage = exception?.Message,
            ExceptionFrames = Frames(exception),
        };
    }

    static IReadOnlyList<LogProperty> Properties(object? state)
    {
        if (state is not IEnumerable<KeyValuePair<string, object?>> values)
        {
            return [];
        }

        var result = new List<LogProperty>();
        foreach (var pair in values)
        {
            if (pair.Key != "{OriginalFormat}")
            {
                result.Add(new LogProperty(pair.Key, Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? "null"));
            }
        }

        return result.AsReadOnly();
    }

    static IReadOnlyList<LogExceptionFrame> Frames(Exception? exception)
    {
        if (exception is null)
        {
            return [];
        }

        return new StackTrace(exception, true).GetFrames().Select(static frame => new LogExceptionFrame(
            frame.GetMethod()?.Name ?? "", frame.GetFileName(), frame.GetFileLineNumber(), frame.GetFileColumnNumber()))
            .ToArray();
    }

    /// <summary>
    /// Whether this repository built the assembly: each <c>Directory.Build.targets</c> stamps its non-test projects,
    /// Turian's with <c>Turian</c> and Gaya's with <c>Gaya</c>.
    /// </summary>
    static bool IsStudioAssembly(Assembly assembly) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(static a => a is { Key: "Mass4.Origin", Value: "Turian" or "Gaya" });

    static bool IsCaller(StackFrame frame)
    {
        var type = frame.GetMethod()?.DeclaringType;
        return type is not null && type != typeof(LogOrigin)
            && type.DeclaringType != typeof(LogBuffer)
            && type.Namespace?.StartsWith("Microsoft.Extensions.Logging", StringComparison.Ordinal) != true;
    }

    internal static bool IsInternal(string origin) => origin == "Editor" || origin == "Turian"
        || origin.StartsWith("Turian.", StringComparison.Ordinal)
        || origin.StartsWith("Studio.", StringComparison.Ordinal)
        || origin.StartsWith("Gaya.", StringComparison.Ordinal)
        || origin.StartsWith("Guinevere", StringComparison.Ordinal)
        || origin.StartsWith("MASS4.Turian", StringComparison.Ordinal)
        || origin.StartsWith("MASS4.Gaya", StringComparison.Ordinal)
        || origin.StartsWith("Microsoft.", StringComparison.Ordinal);
}

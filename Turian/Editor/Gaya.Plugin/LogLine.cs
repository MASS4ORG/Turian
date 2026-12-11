namespace Gaya.Plugin.Turian;

/// <summary>One rendered log line.</summary>
/// <param name="Level">The event's log level.</param>
/// <param name="Timestamp">When the event happened.</param>
/// <param name="Text">The rendered message.</param>
public readonly record struct LogLine(LogLevel Level, DateTimeOffset Timestamp, string Text)
{
    /// <summary>The monotonic id assigned when the event enters the bounded buffer.</summary>
    public long Id { get; init; }

    /// <summary>The logger category that produced the event.</summary>
    public string Category { get; init; } = "";

    /// <summary>Whether the event came from Studio or its engine services.</summary>
    public bool IsInternal { get; init; }

    /// <summary>The caller's source file, when debug symbols provide it.</summary>
    public string? SourceFile { get; init; }

    /// <summary>The caller's source line, or zero when unavailable.</summary>
    public int SourceLine { get; init; }

    /// <summary>The logger event identifier.</summary>
    public EventId EventId { get; init; }

    /// <summary>Detached structured event properties, excluding the rendered message template.</summary>
    public IReadOnlyList<LogProperty> Properties { get; init; } = [];

    /// <summary>The original message template with named placeholders, or null when the event carried none.</summary>
    public string? Template { get; init; }

    /// <summary>Detached snapshot of the template's named values, typed only for primitives, enums as text.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; init; } = LogValueSnapshot.Empty;

    /// <summary>The newline and exception text that follows the message inside <see cref="Text"/>, empty without one.</summary>
    public string Suffix { get; init; } = "";

    /// <summary>The formatted English message alone, without the exception text appended to <see cref="Text"/>.</summary>
    public string Message => Suffix.Length != 0 && Text.EndsWith(Suffix, StringComparison.Ordinal) ? Text[..^Suffix.Length] : Text;

    /// <summary>The exception type name, when the event includes an exception.</summary>
    public string? ExceptionType { get; init; }

    /// <summary>The exception message, when the event includes an exception.</summary>
    public string? ExceptionMessage { get; init; }

    /// <summary>Detached exception frames captured with the event.</summary>
    public IReadOnlyList<LogExceptionFrame> ExceptionFrames { get; init; } = [];
}

/// <summary>A detached structured logger property suitable for display after the source event ends.</summary>
/// <param name="Name">The property name.</param>
/// <param name="Value">The inert string representation of the property value.</param>
public readonly record struct LogProperty(string Name, string Value);

/// <summary>A detached exception stack frame captured when the event is logged.</summary>
/// <param name="Method">The method name, when available.</param>
/// <param name="File">The source file, when debug symbols provide it.</param>
/// <param name="Line">The source line, or zero when unavailable.</param>
/// <param name="Column">The source column, or zero when unavailable.</param>
public readonly record struct LogExceptionFrame(string Method, string? File, int Line, int Column);

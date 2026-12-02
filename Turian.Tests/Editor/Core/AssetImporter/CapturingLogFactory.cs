namespace Turian.Tests;

/// <summary>A logger factory whose loggers keep every rendered message and its level.</summary>
public sealed class CapturingLogFactory : ILoggerFactory
{
    readonly System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Message)> entries = new();

    /// <summary>Gets the rendered messages logged so far.</summary>
    public IReadOnlyCollection<string> Messages => [.. entries.Select(static entry => entry.Message)];

    /// <summary>Gets the rendered messages logged so far at a level.</summary>
    /// <param name="level">The level to keep.</param>
    /// <returns>The messages, in the order they were logged.</returns>
    public string[] At(LogLevel level) =>
        [.. entries.Where(entry => entry.Level == level).Select(static entry => entry.Message)];

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Capture(entries);

    /// <inheritdoc/>
    public void AddProvider(ILoggerProvider provider)
    {
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    sealed class Capture(
        System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Message)> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => entries.Enqueue((logLevel, formatter(state, exception)));
    }
}

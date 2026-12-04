namespace Gaya.Plugin.Turian;

/// <summary>A bounded, append-oriented log store shared by the logger provider and Output panel.</summary>
public static class LogBuffer
{
    const int capacity = 2000;
    static readonly object gate = new();
    static readonly LogLine?[] lines = new LogLine?[capacity];
    static long _firstId = 1;
    static long _nextId = 1;
    static long _clearVersion;
    static long _dropped;

    /// <summary>Notifies listeners when log contents change, on the thread that wrote or cleared them.</summary>
    public static event Action? Changed;

    /// <summary>The provider to add with <c>builder.AddProvider(LogBuffer.Provider)</c>.</summary>
    public static ILoggerProvider Provider { get; } = new BufferLoggerProvider();

    /// <summary>The newest retained event, or null when the buffer is empty.</summary>
    public static LogLine? Latest
    {
        get
        {
            lock (gate)
            {
                var id = _nextId - 1;
                return id >= _firstId ? lines[(int)((id - 1) % capacity)] : null;
            }
        }
    }

    /// <summary>A coherent snapshot of retained lines, oldest first.</summary>
    public static IReadOnlyList<LogLine> Snapshot()
    {
        lock (gate)
        {
            var result = new LogLine[(int)(_nextId - _firstId)];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = lines[(int)((_firstId + i - 1) % capacity)]!.Value;
            }

            return result;
        }
    }

    /// <summary>Reads only the events appended after <paramref name="afterId"/> with current retention metadata.</summary>
    /// <param name="afterId">The last consumed event id.</param>
    /// <param name="knownClearVersion">The clear version from the prior read.</param>
    /// <param name="includeAppended">Whether to copy appended events into the result.</param>
    /// <returns>A coherent delta, or a reset snapshot when the cursor was cleared or evicted.</returns>
    public static LogBufferChanges ReadChanges(long afterId, long knownClearVersion = -1, bool includeAppended = true)
    {
        lock (gate)
        {
            var last = _nextId - 1;
            var reset = knownClearVersion != _clearVersion || afterId < _firstId - 1;
            var start = reset ? _firstId : Math.Max(_firstId, afterId + 1);
            var count = includeAppended ? (int)Math.Max(0, last - start + 1) : 0;
            var appended = count == 0 ? [] : new LogLine[count];
            for (var i = 0; i < appended.Length; i++)
            {
                appended[i] = lines[(int)((start + i - 1) % capacity)]!.Value;
            }

            var evicted = knownClearVersion == _clearVersion
                ? Math.Max(0, _firstId - Math.Max(afterId + 1, 1)) : 0;
            return new LogBufferChanges(appended, _firstId, last, _clearVersion, _dropped, reset, evicted);
        }
    }

    /// <summary>Empties retained events and advances the clear version.</summary>
    public static void Clear()
    {
        lock (gate)
        {
            _firstId = _nextId;
            _clearVersion++;
        }

        Changed?.Invoke();
    }

    static void Add(LogLine line)
    {
        lock (gate)
        {
            var id = _nextId++;
            lines[(int)((id - 1) % capacity)] = line with { Id = id };
            if (_nextId - _firstId > capacity)
            {
                _firstId++;
                _dropped++;
            }
        }

        Changed?.Invoke();
    }

    sealed class BufferLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new BufferLogger(categoryName);
        public void Dispose() { }
    }

    sealed class BufferLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            if (exception is not null)
            {
                message = $"{message}{Environment.NewLine}{exception}";
            }

            var line = LogOrigin.Capture(logLevel, message, category, state, eventId, exception);
            Add(eventId == ProjectPackages.ResolutionFailedEvent ? line with { IsInternal = false } : line);
        }
    }
}

/// <summary>A bounded buffer read with append, retention, and clear metadata.</summary>
/// <param name="Appended">Events to append to an existing projection, or all retained events after reset.</param>
/// <param name="FirstId">The first retained event id, or the next id when empty.</param>
/// <param name="LastId">The last assigned event id.</param>
/// <param name="ClearVersion">The number of clear operations.</param>
/// <param name="DroppedTotal">The cumulative number of events evicted by retention.</param>
/// <param name="Reset">Whether the consumer must replace its retained projection.</param>
/// <param name="EvictedCount">The number of event ids after the cursor that retention has removed.</param>
public readonly record struct LogBufferChanges(IReadOnlyList<LogLine> Appended, long FirstId, long LastId,
    long ClearVersion, long DroppedTotal, bool Reset, long EvictedCount);

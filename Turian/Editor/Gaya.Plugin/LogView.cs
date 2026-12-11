namespace Gaya.Plugin.Turian;

/// <summary>
/// The projection of the raw log buffer into what the Output panel draws: the message filter, the
/// severity toggles and the collapse pass that merges consecutive duplicates into one row with a
/// count. Kept side-effect free so the panel stays a thin shell over the rules, and the rules stay
/// testable.
/// </summary>
public static class LogView
{
    /// <summary>
    /// Whether a level survives the Output panel's severity toggles.
    /// </summary>
    /// <param name="level">The event's log level.</param>
    /// <param name="errors">Whether the Errors toggle is on; gates <see cref="LogLevel.Critical"/> and <see cref="LogLevel.Error"/>.</param>
    /// <param name="warnings">Whether the Warnings toggle is on; gates <see cref="LogLevel.Warning"/>.</param>
    /// <param name="log">Whether Debug and Trace are visible.</param>
    /// <param name="information">Whether Information is visible; null uses the Debug toggle.</param>
    /// <returns>True when the level is visible under the given toggles.</returns>
    public static bool Visible(LogLevel level, bool errors, bool warnings, bool log, bool? information = null) => level switch
    {
        LogLevel.Critical or LogLevel.Error => errors,
        LogLevel.Warning => warnings,
        LogLevel.Information => information ?? log,
        LogLevel.Debug or LogLevel.Trace => log,
        _ => false,
    };

    /// <summary>
    /// Turns the raw buffer into the rows the panel draws: the text filter and the severity toggles
    /// decide what stays, and when <paramref name="collapse"/> is set, consecutive duplicate messages
    /// merge into one row carrying the number of iterations it stands for. Collapsing operates on the
    /// already-filtered stream, so a toggle that hides a message does not break its neighbour's run.
    /// </summary>
    /// <param name="lines">The raw buffered lines, oldest first.</param>
    /// <param name="filter">The message substring filter; empty keeps everything.</param>
    /// <param name="errors">Whether error rows are visible.</param>
    /// <param name="warnings">Whether warning rows are visible.</param>
    /// <param name="log">Whether the non-error/warning rows are visible.</param>
    /// <param name="collapse">Whether consecutive duplicates collapse into one row with a count.</param>
    /// <param name="information">Whether Information rows are visible; null uses the Debug toggle.</param>
    /// <param name="studio">Whether events from Studio and engine services are visible.</param>
    /// <returns>The visible rows, oldest first.</returns>
    public static IReadOnlyList<LogRow> Project(IReadOnlyList<LogLine> lines, string filter,
        bool errors, bool warnings, bool log, bool collapse, bool? information = null, bool studio = true)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(filter);
        var rows = new List<LogRow>();
        var query = LogSearchQuery.Parse(filter);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (!Matches(line, query, errors, warnings, log, information, studio))
            {
                continue;
            }

            if (!collapse || rows.Count == 0 || !SameEvent(rows[^1].Line, line))
            {
                rows.Add(new LogRow(line, 1, index) { LastId = line.Id == 0 ? index + 1L : line.Id });
            }
            else
            {
                rows[^1] = rows[^1] with
                {
                    Count = rows[^1].Count + 1,
                    LastId = line.Id == 0 ? index + 1L : line.Id
                };
            }
        }

        return rows;
    }

    /// <summary>
    /// How many buffered entries each severity filter would show, for the counts beside the toggles. Counts ignore
    /// the text filter and the severity toggles themselves, so a hidden category still shows what it holds.
    /// </summary>
    /// <param name="lines">The raw buffered lines.</param>
    /// <param name="studio">Whether events from Studio and engine services count.</param>
    /// <returns>The entries per category.</returns>
    public static LogCounts Count(IReadOnlyList<LogLine> lines, bool studio)
    {
        ArgumentNullException.ThrowIfNull(lines);
        int errors = 0, warnings = 0, information = 0, debug = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (!studio && line.IsInternal)
            {
                continue;
            }

            switch (line.Level)
            {
                case LogLevel.Critical or LogLevel.Error:
                    errors++;
                    break;
                case LogLevel.Warning:
                    warnings++;
                    break;
                case LogLevel.Information:
                    information++;
                    break;
                case LogLevel.Debug or LogLevel.Trace:
                    debug++;
                    break;
            }
        }

        return new LogCounts(errors, warnings, information, debug);
    }

    internal static bool Matches(LogLine line, LogSearchQuery query, bool errors, bool warnings, bool debug,
        bool? information, bool studio, Func<LogLine, string?>? translate = null) => (studio || !line.IsInternal)
        && Visible(line.Level, errors, warnings, debug, information)
        && query.Matches(line, translate);

    static bool SameEvent(LogLine first, LogLine second) => first.Level == second.Level
        && first.Text == second.Text && first.Category == second.Category
        && first.IsInternal == second.IsInternal && first.SourceFile == second.SourceFile
        && first.SourceLine == second.SourceLine && first.EventId.Equals(second.EventId)
        && first.ExceptionType == second.ExceptionType && first.ExceptionMessage == second.ExceptionMessage
        && first.Properties.SequenceEqual(second.Properties)
        && first.ExceptionFrames.SequenceEqual(second.ExceptionFrames);

    /// <summary>
    /// Reduces a message to its first <paramref name="lineCount"/> lines, the cap the Entry Lines
    /// setting puts on a list entry — the full message stays reachable in the details pane. An
    /// ellipsis marks a message cut short.
    /// </summary>
    /// <param name="text">The message.</param>
    /// <param name="lineCount">The maximum number of lines to keep; one keeps a single line.</param>
    /// <returns>The message reduced to at most <paramref name="lineCount"/> lines.</returns>
    public static string FirstLines(string text, int lineCount)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (lineCount <= 1)
        {
            var line = text.Split('\n')[0];
            return line.Length < text.Length ? line + "…" : line;
        }

        var lines = text.Split('\n');
        if (lines.Length <= lineCount)
        {
            return text;
        }

        return string.Join('\n', lines.Take(lineCount)) + "…";
    }
}

/// <summary>A parsed Output filter that searches a message, category, or source path.</summary>
readonly record struct LogSearchQuery(string Text, string Category, string Source)
{
    /// <summary>Parses a bare message search or a category/source-qualified search.</summary>
    /// <param name="filter">The filter text entered in the Output panel.</param>
    /// <returns>The parsed search fields.</returns>
    public static LogSearchQuery Parse(string filter)
    {
        var offset = 0;
        string category = "", source = "";
        var qualified = false;
        SkipWhitespace(filter, ref offset);
        while (TryReadQualifier(filter, ref offset, out var kind))
        {
            qualified = true;
            var value = ReadValue(filter, ref offset);
            if (kind == "category")
            {
                category = value;
            }
            else
            {
                source = value;
            }

            SkipWhitespace(filter, ref offset);
        }

        if (!qualified)
        {
            return new LogSearchQuery(filter, "", "");
        }

        return new LogSearchQuery(filter[offset..].Trim(), category, source);
    }

    /// <summary>Whether an event matches the parsed search.</summary>
    /// <param name="line">The event to inspect.</param>
    /// <param name="translate">The line's translated display text, or null; a message search matches it as well as the English text.</param>
    /// <returns>True when the selected message, category, or source path matches.</returns>
    public bool Matches(LogLine line, Func<LogLine, string?>? translate = null) => (Text.Length == 0
            || line.Text.Contains(Text, StringComparison.OrdinalIgnoreCase)
            || translate?.Invoke(line)?.Contains(Text, StringComparison.OrdinalIgnoreCase) == true)
        && (Category.Length == 0
            || line.Category.Contains(Category, StringComparison.OrdinalIgnoreCase))
        && (Source.Length == 0 || HasSource(line, Source));

    static bool HasSource(LogLine line, string source) =>
        line.SourceFile?.Contains(source, StringComparison.OrdinalIgnoreCase) == true
        || line.ExceptionFrames.Any(frame => frame.File?.Contains(source, StringComparison.OrdinalIgnoreCase) == true);

    static bool TryReadQualifier(string filter, ref int offset, out string kind)
    {
        var remaining = filter.AsSpan(offset);
        if (remaining.StartsWith("category:", StringComparison.OrdinalIgnoreCase))
        {
            kind = "category";
            offset += 9;
            SkipWhitespace(filter, ref offset);
            return true;
        }

        if (remaining.StartsWith("source:", StringComparison.OrdinalIgnoreCase))
        {
            kind = "source";
            offset += 7;
            SkipWhitespace(filter, ref offset);
            return true;
        }

        kind = "";
        return false;
    }

    static string ReadValue(string filter, ref int offset)
    {
        if (offset < filter.Length && filter[offset] == '"')
        {
            var start = ++offset;
            while (offset < filter.Length && filter[offset] != '"')
            {
                offset++;
            }

            var value = filter[start..offset];
            if (offset < filter.Length)
            {
                offset++;
            }

            return value;
        }

        var unquotedStart = offset;
        while (offset < filter.Length && !char.IsWhiteSpace(filter[offset]))
        {
            offset++;
        }

        return filter[unquotedStart..offset];
    }

    static void SkipWhitespace(string filter, ref int offset)
    {
        while (offset < filter.Length && char.IsWhiteSpace(filter[offset]))
        {
            offset++;
        }
    }
}

/// <summary>Settings that determine which retained events appear in an incremental projection.</summary>
/// <param name="Filter">A message substring with optional category and source qualifiers.</param>
/// <param name="Errors">Whether error and critical events appear.</param>
/// <param name="Warnings">Whether warning events appear.</param>
/// <param name="Log">Whether debug and trace events appear.</param>
/// <param name="Collapse">Whether consecutive matching duplicate events merge.</param>
/// <param name="Information">Whether information events appear; null follows Log.</param>
/// <param name="Studio">Whether internal Studio events appear.</param>
/// <param name="Locale">The language the rows are drawn in; a change re-projects, so cached text and heights follow it.</param>
/// <param name="Translate">The translated display text of a line, or null for English; the search matches it too.</param>
public readonly record struct LogProjectionOptions(string Filter, bool Errors,
    bool Warnings, bool Log, bool Collapse, bool? Information, bool Studio, string Locale = "",
    Func<LogLine, string?>? Translate = null);

/// <summary>Maintains the visible log rows as a bounded stream advances.</summary>
public sealed class LogProjection
{
    readonly Queue<LogLine> retained = new();
    readonly Queue<LogLine> matching = [];
    readonly IndexedDeque<LogRow> rows = [];
    LogProjectionOptions? options;
    LogSearchQuery query;
    int errors, warnings, information, debug;
    long lastId;

    /// <summary>The current projected rows, oldest first.</summary>
    public IReadOnlyList<LogRow> Rows => rows;

    /// <summary>Severity counts for the current Studio visibility setting.</summary>
    public LogCounts Counts => new(errors, warnings, information, debug);

    /// <summary>Advances when the row projection changes.</summary>
    public long Revision { get; private set; }

    /// <summary>The first row whose height or content changed in the latest update, or -1 when unchanged.</summary>
    public int FirstChangedRow { get; private set; } = -1;

    /// <summary>The number of projected rows removed from the head in the latest update.</summary>
    public int RemovedLeadingRows { get; private set; }

    /// <summary>Consumes new events and evictions without rescanning retained events on steady-state updates.</summary>
    /// <param name="changes">The latest bounded buffer delta.</param>
    /// <param name="nextOptions">The filter and collapse settings.</param>
    public void Update(LogBufferChanges changes, LogProjectionOptions nextOptions)
    {
        ArgumentNullException.ThrowIfNull(nextOptions.Filter);
        FirstChangedRow = -1;
        RemovedLeadingRows = 0;
        var stateChanged = changes.Reset;
        var settingsChanged = options != nextOptions;
        if (settingsChanged)
        {
            query = LogSearchQuery.Parse(nextOptions.Filter);
        }

        if (changes.Reset)
        {
            retained.Clear();
            rows.Clear();
            matching.Clear();
            errors = warnings = information = debug = 0;
            lastId = changes.FirstId - 1;
        }
        else
        {
            while (retained.Count > 0 && retained.Peek().Id < changes.FirstId)
            {
                Remove(retained.Dequeue(), options ?? nextOptions);
                stateChanged = true;
            }
        }

        if (settingsChanged && !changes.Reset)
        {
            rows.Clear();
            matching.Clear();
            errors = warnings = information = debug = 0;
            foreach (var existing in retained)
            {
                Add(existing, nextOptions);
            }
        }

        options = nextOptions;
        if (changes.Reset || settingsChanged)
        {
            FirstChangedRow = 0;
            RemovedLeadingRows = 0;
        }

        foreach (var line in changes.Appended)
        {
            if (line.Id <= lastId && !changes.Reset)
            {
                continue;
            }

            retained.Enqueue(line);
            Add(line, nextOptions);
            lastId = line.Id;
            stateChanged = true;
        }

        if (FirstChangedRow >= 0 || stateChanged || settingsChanged)
        {
            Revision++;
            if ((changes.Reset || settingsChanged) && rows.Count > 0 && FirstChangedRow < 0)
            {
                FirstChangedRow = 0;
            }
        }
    }

    void Add(LogLine line, LogProjectionOptions current)
    {
        Count(line, current.Studio, 1);
        if (!Matches(line, current))
        {
            return;
        }

        matching.Enqueue(line);
        if (current.Collapse && rows.Count > 0 && SameEvent(rows[^1].Line, line))
        {
            rows[^1] = rows[^1] with { Count = rows[^1].Count + 1, LastId = line.Id };
            FirstChangedRow = FirstChangedRow < 0 ? rows.Count - 1 : Math.Min(FirstChangedRow, rows.Count - 1);
        }
        else
        {
            rows.Add(new LogRow(line, 1, (int)(line.Id - 1)) { LastId = line.Id });
            FirstChangedRow = FirstChangedRow < 0 ? rows.Count - 1 : Math.Min(FirstChangedRow, rows.Count - 1);
        }
    }

    void Remove(LogLine line, LogProjectionOptions current)
    {
        Count(line, current.Studio, -1);
        if (matching.Count == 0 || matching.Peek().Id != line.Id)
        {
            return;
        }

        _ = matching.Dequeue();
        if (current.Collapse && rows[0].Count > 1)
        {
            var representative = matching.Peek();
            rows[0] = rows[0] with
            {
                Line = representative,
                Count = rows[0].Count - 1,
                RawIndex = (int)(representative.Id - 1)
            };
        }
        else
        {
            rows.RemoveFirst();
            RemovedLeadingRows++;
        }
    }

    void Count(LogLine line, bool studio, int delta)
    {
        if (!studio && line.IsInternal)
        {
            return;
        }

        switch (line.Level)
        {
            case LogLevel.Critical or LogLevel.Error: errors += delta; break;
            case LogLevel.Warning: warnings += delta; break;
            case LogLevel.Information: information += delta; break;
            case LogLevel.Debug or LogLevel.Trace: debug += delta; break;
        }
    }

    bool Matches(LogLine line, LogProjectionOptions current) =>
        LogView.Matches(line, query, current.Errors, current.Warnings, current.Log,
            current.Information, current.Studio, current.Translate);

    static bool SameEvent(LogLine first, LogLine second) => first.Level == second.Level
        && first.Text == second.Text && first.Category == second.Category
        && first.IsInternal == second.IsInternal && first.SourceFile == second.SourceFile
        && first.SourceLine == second.SourceLine && first.EventId.Equals(second.EventId)
        && first.ExceptionType == second.ExceptionType && first.ExceptionMessage == second.ExceptionMessage
        && first.Properties.SequenceEqual(second.Properties)
        && first.ExceptionFrames.SequenceEqual(second.ExceptionFrames);

}

sealed class IndexedDeque<T> : IReadOnlyList<T>
{
    readonly List<T> items = [];
    int head;

    public int Count => items.Count - head;
    public T this[int index]
    {
        get => items[head + index];
        set => items[head + index] = value;
    }
    public void Add(T item) => items.Add(item);
    public void Clear() { items.Clear(); head = 0; }
    public void RemoveFirst()
    {
        items[head] = default!;
        head++;
        if (head >= 512 && head * 2 >= items.Count)
        {
            items.RemoveRange(0, head);
            head = 0;
        }
    }
    public IEnumerator<T> GetEnumerator() => items.Skip(head).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The number of buffered entries in each severity category of the Output panel.</summary>
/// <param name="Errors">Errors and critical failures.</param>
/// <param name="Warnings">Warnings.</param>
/// <param name="Information">Information messages.</param>
/// <param name="Debug">Debug and trace messages.</param>
public readonly record struct LogCounts(int Errors, int Warnings, int Information, int Debug);

/// <summary>One visible row of the Output panel.</summary>
/// <param name="Line">The representative buffered line.</param>
/// <param name="Count">What collapse merged into it; 1 means the message appeared once.</param>
/// <param name="RawIndex">The line's position in the raw buffer — the row's stable id while other lines scroll by.</param>
public readonly record struct LogRow(LogLine Line, int Count, int RawIndex)
{
    /// <summary>The stable event id represented by this row.</summary>
    public long Id => Line.Id == 0 ? RawIndex + 1L : Line.Id;

    /// <summary>The newest event represented by this collapsed row.</summary>
    public long LastId { get; init; }

    /// <summary>The newest event id, including the fallback for directly constructed rows.</summary>
    public long EndId => LastId == 0 ? Id : LastId;
}

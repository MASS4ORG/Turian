namespace Gaya.TextEditor.Dap;

public sealed partial class BreakpointStore
{
    /// <summary>The user's breakpoints as JSON, for the host to keep; what an adapter said about them is left out.</summary>
    public string Serialize()
    {
        List<PersistedBreakpoint> saved;
        lock (gate)
        {
            saved =
            [
                .. byPath.Values.SelectMany(static list => list).Select(static b => new PersistedBreakpoint(
                    b.Path, b.Line, b.Column, b.Condition, b.HitCondition, b.LogMessage, b.Enabled)),
            ];
        }
        return JsonSerializer.Serialize(new BreakpointDocument(saved), DebugPersistenceContext.Default.BreakpointDocument);
    }

    /// <summary>Replaces every breakpoint with those of a document <see cref="Serialize"/> wrote.</summary>
    /// <exception cref="JsonException">The text is not such a document; the store is left as it was.</exception>
    public void Load(string json)
    {
        var document = JsonSerializer.Deserialize(json, DebugPersistenceContext.Default.BreakpointDocument)
            ?? throw new JsonException("The breakpoint document is empty");
        if (document.Breakpoints is null)
        {
            throw new JsonException("The breakpoint document has no breakpoints");
        }
        string[] paths;
        lock (gate)
        {
            paths = [.. byPath.Values.Where(static list => list.Count > 0).Select(static list => list[0].Path)];
            byPath.Clear();
            foreach (var saved in document.Breakpoints)
            {
                var key = Normalize(saved.Path);
                var list = ListFor(key);
                list.Add(new SourceBreakpoint(
                    ++lastId, list.Count > 0 ? list[0].Path : key, saved.Line, saved.Column, saved.Condition,
                    saved.HitCondition, saved.LogMessage, saved.Enabled));
            }
            paths = [.. paths.Concat(byPath.Values.Select(static list => list[0].Path)).Distinct(PathComparer)];
        }
        Raise(BreakpointChangeKind.Edited, paths);
    }
}

/// <summary>The saved form of the breakpoints.</summary>
/// <param name="Breakpoints">All of them.</param>
public sealed record BreakpointDocument(List<PersistedBreakpoint> Breakpoints);

/// <summary>The saved form of one breakpoint: what the user set, not what an adapter made of it.</summary>
/// <param name="Path">The file.</param>
/// <param name="Line">The line.</param>
/// <param name="Column">The column.</param>
/// <param name="Condition">The condition.</param>
/// <param name="HitCondition">The hit condition.</param>
/// <param name="LogMessage">The log message.</param>
/// <param name="Enabled">Whether it is on.</param>
public sealed record PersistedBreakpoint(
    string Path,
    int Line,
    int? Column = null,
    string? Condition = null,
    string? HitCondition = null,
    string? LogMessage = null,
    bool Enabled = true);

/// <summary>The saved form of the exception filters the user turned on.</summary>
/// <param name="Selected">Their identifiers.</param>
public sealed record ExceptionFilterDocument(List<string> Selected);

/// <summary>The source-generated serializer of what the host saves about debugging.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BreakpointDocument))]
[JsonSerializable(typeof(ExceptionFilterDocument))]
public sealed partial class DebugPersistenceContext : JsonSerializerContext;

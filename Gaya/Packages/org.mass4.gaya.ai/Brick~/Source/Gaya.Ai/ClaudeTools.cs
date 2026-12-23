using System.Collections.Frozen;

namespace Gaya.Ai;

/// <summary>What Claude Code's tools mean to the studio.</summary>
static class ClaudeTools
{
    static readonly FrozenDictionary<string, ToolKind> Kinds = new Dictionary<string, ToolKind>(StringComparer.Ordinal)
    {
        ["Read"] = ToolKind.Read,
        ["Edit"] = ToolKind.Edit,
        ["Write"] = ToolKind.Edit,
        ["MultiEdit"] = ToolKind.Edit,
        ["NotebookEdit"] = ToolKind.Edit,
        ["Bash"] = ToolKind.Execute,
        ["Grep"] = ToolKind.Search,
        ["Glob"] = ToolKind.Search,
        ["WebFetch"] = ToolKind.Fetch,
        ["WebSearch"] = ToolKind.Fetch,
        ["Task"] = ToolKind.Delegate,
        ["Agent"] = ToolKind.Delegate,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static ToolKind Kind(string name) => Kinds.GetValueOrDefault(name, ToolKind.Other);

    public static string Title(string name, JsonObject input)
    {
        var subject = Kind(name) switch
        {
            ToolKind.Execute => input.Str("command"),
            ToolKind.Read or ToolKind.Edit => input.Str("file_path") ?? input.Str("notebook_path"),
            ToolKind.Search => input.Str("pattern"),
            ToolKind.Fetch => input.Str("url") ?? input.Str("query"),
            ToolKind.Delegate => input.Str("description"),
            _ => null,
        };
        if (subject is null)
        {
            return name;
        }

        return Kind(name) == ToolKind.Execute ? subject : $"{name} {subject}";
    }

    public static ToolCall Call(string id, string name, JsonObject input)
    {
        var path = input.Str("file_path") ?? input.Str("notebook_path") ?? input.Str("path");
        return new(id, Title(name, input), Kind(name), ToolStatus.Running)
        {
            Files = path is null ? [] : [path],
            Edits = path is null || Kind(name) != ToolKind.Edit ? [] : [.. Edits(name, path, input)],
        };
    }

    static IEnumerable<FileEdit> Edits(string name, string path, JsonObject input) => name switch
    {
        "Edit" => [new(path, input.Str("old_string"), input.Text("new_string"))],
        "MultiEdit" => input.Items("edits")
            .Select(edit => new FileEdit(path, edit.Str("old_string"), edit.Text("new_string"))),
        "Write" => [new(path, null, input.Text("content"))],
        "NotebookEdit" => [new(path, null, input.Text("new_source"))],
        _ => [],
    };

    /// <summary>What accepting the permission updates grants, which can be much more than the one request.</summary>
    public static string Grant(JsonArray updates)
    {
        var what = string.Join(", ", updates.Select(static update => update.Str("type") switch
        {
            "setMode" => update.Str("mode") == "acceptEdits" ? "all edits" : $"mode {update.Str("mode")}",
            "addRules" or "replaceRules" => string.Join(", ", update.Items("rules").Select(Rule)),
            "addDirectories" => string.Join(", ", update.At("directories") as JsonArray ?? []),
            var other => other,
        }));
        return updates.All(static update => update.Str("destination") == "session")
            ? $"Allow {what} for this session"
            : $"Allow {what} always (saved in Claude's settings)";
    }

    static string Rule(JsonNode rule) => rule.Str("ruleContent") is { Length: > 0 } content
        ? $"{rule.Str("toolName")}({content})"
        : rule.Text("toolName");

    public static IReadOnlyList<PlanStep>? Plan(JsonObject input) =>
        input.At("todos") is not JsonArray
            ? null
            :
            [
                .. input.Items("todos").Select(static todo => new PlanStep(todo.Text("content"),
                    todo.Str("status") switch
                    {
                        "completed" => PlanStatus.Done,
                        "in_progress" => PlanStatus.Active,
                        _ => PlanStatus.Pending,
                    })),
            ];
}

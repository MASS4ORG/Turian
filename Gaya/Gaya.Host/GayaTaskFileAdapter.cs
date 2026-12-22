namespace Gaya.Host;

/// <summary>
/// Reads <c>.gaya/tasks.json</c>: an object with an optional <c>version</c> of 1 and a <c>tasks</c> array. A task has
/// <c>label</c> and <c>command</c>, and optionally <c>type</c> (<c>process</c>, the default, or <c>shell</c>),
/// <c>args</c>, <c>cwd</c>, <c>env</c>, <c>group</c> (<c>build</c>, <c>run</c>, <c>test</c>, <c>other</c>), <c>default</c>,
/// <c>dependsOn</c> and <c>dependsOrder</c>. Any other field is refused. Comments and trailing commas are accepted.
/// </summary>
sealed class GayaTaskFileAdapter : TaskFileAdapter
{
    static readonly HashSet<string> FileKeys = new(["version", "tasks", "$schema"], StringComparer.Ordinal);

    static readonly HashSet<string> TaskKeys = new(
        ["label", "type", "command", "args", "cwd", "env", "group", "default", "dependsOn", "dependsOrder"],
        StringComparer.Ordinal);

    /// <inheritdoc />
    protected override WorkspaceTaskFileFormat Format => WorkspaceTaskFileFormat.Gaya;

    /// <inheritdoc />
    protected override TaskVariableDialect Dialect => TaskVariableDialect.Braced;

    /// <inheritdoc />
    protected override void Parse(JsonElement root, TaskFileDraft draft)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            draft.Fail("The file must be a JSON object with a \"tasks\" array.");
            return;
        }

        List<string> errors = [];
        var file = new TaskFields(root, errors);
        if (file.Raw("version") is { } version && !(version.ValueKind == JsonValueKind.Number
                                                   && version.TryGetInt32(out var number) && number == 1))
        {
            errors.Add("\"version\" must be 1.");
        }

        file.RejectOthers(FileKeys);
        if (file.Raw("tasks") is { } tasks && tasks.ValueKind != JsonValueKind.Array)
        {
            errors.Add("\"tasks\" must be an array.");
        }

        if (errors.Count > 0)
        {
            errors.ForEach(draft.Fail);
            return;
        }

        if (file.Raw("tasks") is { } list)
        {
            var index = 0;
            foreach (var element in list.EnumerateArray())
            {
                ParseTask(element, index++, draft);
            }
        }
    }

    static void ParseTask(JsonElement element, int index, TaskFileDraft draft)
    {
        List<string> errors = [];
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add("A task must be a JSON object.");
            draft.Add(null, index, errors, null);
            return;
        }

        var fields = new TaskFields(element, errors);
        var label = fields.Text("label");
        var type = fields.Text("type") ?? "process";
        var command = fields.Text("command");
        var (group, isDefault) = GroupOf(fields, errors);
        if (string.IsNullOrWhiteSpace(label))
        {
            errors.Add("\"label\" is required.");
        }

        if (type is not ("process" or "shell"))
        {
            errors.Add($"\"type\" must be \"process\" or \"shell\", not \"{type}\".");
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            errors.Add("\"command\" is required.");
        }

        var task = new DraftTask(label ?? string.Empty, type == "shell", command ?? string.Empty, fields.Texts("args"),
            fields.Text("cwd"), fields.Map("env"), group, isDefault, fields.Texts("dependsOn", allowSingle: true),
            fields.DependsInParallel("dependsOrder"));
        fields.RejectOthers(TaskKeys);
        draft.Add(label, index, errors, task);
    }

    static (WorkspaceTaskGroup Group, bool IsDefault) GroupOf(TaskFields fields, List<string> errors)
    {
        var isDefault = fields.Flag("default") ?? false;
        switch (fields.Text("group")?.ToLowerInvariant())
        {
            case null or "other":
                return (WorkspaceTaskGroup.Other, isDefault);
            case "build":
                return (WorkspaceTaskGroup.Build, isDefault);
            case "run":
                return (WorkspaceTaskGroup.Run, isDefault);
            case "test":
                return (WorkspaceTaskGroup.Test, isDefault);
            default:
                errors.Add($"\"group\" must be \"build\", \"run\", \"test\" or \"other\", not \"{fields.Text("group")}\".");
                return (WorkspaceTaskGroup.Other, isDefault);
        }
    }
}

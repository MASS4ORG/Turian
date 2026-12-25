namespace Gaya.Host;

/// <summary>
/// Reads <c>.vscode/tasks.json</c> (version 2.0.0). Supported: <c>shell</c> and <c>process</c> tasks with
/// <c>label</c>, <c>command</c>, <c>args</c> (plain strings), <c>options.cwd</c> and <c>options.env</c>, <c>group</c> as
/// <c>build</c>, <c>test</c> or <c>none</c> (or an object with <c>kind</c> and <c>isDefault</c>), and <c>dependsOn</c> with
/// <c>dependsOrder</c>. Presentation-only fields are dropped. Everything else, such as problem matchers, background tasks,
/// <c>runOptions</c>, platform overrides, <c>inputs</c> and extension task types, is refused by name.
/// </summary>
sealed class VsCodeTaskFileAdapter : TaskFileAdapter
{
    static readonly HashSet<string> FileKeys = new(["version", "tasks"], StringComparer.Ordinal);

    static readonly HashSet<string> TaskKeys = new(
        ["label", "type", "command", "args", "options", "group", "dependsOn", "dependsOrder"], StringComparer.Ordinal);

    static readonly HashSet<string> Presentation = new(
        ["presentation", "icon", "detail", "hide", "promptOnClose"], StringComparer.Ordinal);

    static readonly HashSet<string> OptionKeys = new(["cwd", "env"], StringComparer.Ordinal);

    /// <inheritdoc />
    protected override WorkspaceTaskFileFormat Format => WorkspaceTaskFileFormat.VsCode;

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
        if (file.Text("version") is { } version && version != "2.0.0")
        {
            errors.Add($"\"version\" {version} is not supported; only 2.0.0 is.");
        }

        if (file.Raw("inputs") is { } inputs && !(inputs.ValueKind == JsonValueKind.Array && inputs.GetArrayLength() == 0))
        {
            errors.Add("\"inputs\" are not supported.");
        }

        file.RejectOthers(FileKeys, new HashSet<string>(["inputs"], StringComparer.Ordinal));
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
        var type = fields.Text("type");
        var command = fields.Text("command");
        if (string.IsNullOrWhiteSpace(label))
        {
            errors.Add("\"label\" is required.");
        }

        if (type is not ("process" or "shell"))
        {
            errors.Add(type is null ? "\"type\" is required: \"shell\" or \"process\"."
                : $"Task type \"{type}\" is not supported; use \"shell\" or \"process\".");
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            errors.Add("\"command\" is required; tasks that only group their dependencies are not supported.");
        }

        var (cwd, env) = Options(fields, errors);
        var (group, isDefault) = GroupOf(fields, errors);
        var task = new DraftTask(label ?? string.Empty, type == "shell", command ?? string.Empty, fields.Texts("args"),
            cwd, env, group, isDefault, fields.Texts("dependsOn", allowSingle: true),
            fields.DependsInParallel("dependsOrder"));
        fields.RejectOthers(TaskKeys, Presentation);
        draft.Add(label, index, errors, task);
    }

    static (string? WorkingDirectory, IReadOnlyDictionary<string, string> Environment) Options(
        TaskFields fields, List<string> errors)
    {
        if (fields.Raw("options") is not { } options)
        {
            return (null, new Dictionary<string, string>());
        }

        if (options.ValueKind != JsonValueKind.Object)
        {
            errors.Add("\"options\" must be an object.");
            return (null, new Dictionary<string, string>());
        }

        var inner = new List<string>();
        var reader = new TaskFields(options, inner);
        var result = (reader.Text("cwd"), reader.Map("env"));
        reader.RejectOthers(OptionKeys);
        errors.AddRange(inner.Select(static error => "options: " + error));
        return result;
    }

    static (WorkspaceTaskGroup Group, bool IsDefault) GroupOf(TaskFields fields, List<string> errors)
    {
        if (fields.Raw("group") is not { } group)
        {
            return (WorkspaceTaskGroup.Other, false);
        }

        var kind = group.ValueKind == JsonValueKind.String ? group.GetString() : null;
        var isDefault = false;
        if (group.ValueKind == JsonValueKind.Object)
        {
            var inner = new List<string>();
            var reader = new TaskFields(group, inner);
            kind = reader.Text("kind");
            isDefault = reader.Flag("isDefault") ?? false;
            reader.RejectOthers(new HashSet<string>(["kind", "isDefault"], StringComparer.Ordinal));
            errors.AddRange(inner.Select(static error => "group: " + error));
        }

        switch (kind)
        {
            case "build":
                return (WorkspaceTaskGroup.Build, isDefault);
            case "test":
                return (WorkspaceTaskGroup.Test, isDefault);
            case "none":
                return (WorkspaceTaskGroup.Other, isDefault);
            default:
                errors.Add("\"group\" must be \"build\", \"test\" or \"none\", or an object with \"kind\" and \"isDefault\".");
                return (WorkspaceTaskGroup.Other, isDefault);
        }
    }
}

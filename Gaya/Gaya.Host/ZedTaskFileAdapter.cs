namespace Gaya.Host;

/// <summary>
/// Reads <c>.zed/tasks.json</c>: an array of tasks. Zed runs every task through a shell, so every task here is a shell
/// task: <c>command</c> is shell text and each of <c>args</c> is quoted. Supported are <c>label</c>, <c>command</c>,
/// <c>args</c>, <c>env</c>, <c>cwd</c>, <c>shell</c> set to <c>"system"</c> and the variable <c>$ZED_WORKTREE_ROOT</c>.
/// Where a task shows up (<c>use_new_terminal</c>, <c>reveal</c>, <c>reveal_target</c>, <c>hide</c>, <c>tags</c>) is dropped;
/// <c>allow_concurrent_runs</c>, other shells and every other field are refused by name.
/// </summary>
sealed class ZedTaskFileAdapter : TaskFileAdapter
{
    static readonly HashSet<string> TaskKeys = new(
        ["label", "command", "args", "env", "cwd", "shell", "allow_concurrent_runs"], StringComparer.Ordinal);

    static readonly HashSet<string> Presentation = new(
        ["use_new_terminal", "reveal", "reveal_target", "hide", "tags"], StringComparer.Ordinal);

    /// <inheritdoc />
    protected override WorkspaceTaskFileFormat Format => WorkspaceTaskFileFormat.Zed;

    /// <inheritdoc />
    protected override TaskVariableDialect Dialect => TaskVariableDialect.Zed;

    /// <inheritdoc />
    protected override void Parse(JsonElement root, TaskFileDraft draft)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            draft.Fail("The file must be a JSON array of tasks.");
            return;
        }

        var index = 0;
        foreach (var element in root.EnumerateArray())
        {
            ParseTask(element, index++, draft);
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
        var command = fields.Text("command");
        if (string.IsNullOrWhiteSpace(label))
        {
            errors.Add("\"label\" is required.");
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            errors.Add("\"command\" is required.");
        }

        if (fields.Has("shell") && fields.Text("shell") != "system")
        {
            errors.Add("\"shell\" other than \"system\" is not supported.");
        }

        if (fields.Flag("allow_concurrent_runs") == true)
        {
            errors.Add("\"allow_concurrent_runs\" is not supported; running a task again restarts it.");
        }

        var task = new DraftTask(label ?? string.Empty, true, command ?? string.Empty, fields.Texts("args"),
            fields.Text("cwd"), fields.Map("env"), WorkspaceTaskGroup.Other, false, [], true);
        fields.RejectOthers(TaskKeys, Presentation);
        draft.Add(label, index, errors, task);
    }
}

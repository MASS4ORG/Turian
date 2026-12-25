namespace Gaya.Host;

/// <summary>A task as a file format described it, before variables, dependencies and the shell are resolved.</summary>
/// <param name="Label">What the task is called and how others depend on it.</param>
/// <param name="Shell">Whether the command is shell text instead of a program.</param>
/// <param name="Command">The program, or the shell text.</param>
/// <param name="Arguments">The arguments.</param>
/// <param name="WorkingDirectory">The working folder as written, or null for the workspace root.</param>
/// <param name="Environment">The variables added to the environment, as written.</param>
/// <param name="Group">What the task is for.</param>
/// <param name="IsDefault">Whether the task is its group's default.</param>
/// <param name="DependsOn">The labels of the tasks that run first.</param>
/// <param name="Parallel">Whether the dependencies start together.</param>
sealed record DraftTask(
    string Label,
    bool Shell,
    string Command,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment,
    WorkspaceTaskGroup Group,
    bool IsDefault,
    IReadOnlyList<string> DependsOn,
    bool Parallel);

/// <summary>What an adapter found in a file: the tasks it accepted and what it refused.</summary>
sealed class TaskFileDraft
{
    /// <summary>The tasks the adapter accepted, in file order.</summary>
    public List<DraftTask> Tasks { get; } = [];

    /// <summary>Every problem found so far.</summary>
    public List<WorkspaceTaskIssue> Issues { get; } = [];

    /// <summary>The labels of the tasks the adapter refused, so a dependency on one says why it cannot run.</summary>
    public HashSet<string> Rejected { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether the file as a whole is unusable, so no task is offered.</summary>
    public bool FileFailed { get; private set; }

    /// <summary>Marks the whole file unusable.</summary>
    /// <param name="message">What is wrong.</param>
    public void Fail(string message)
    {
        FileFailed = true;
        Issues.Add(new WorkspaceTaskIssue(null, message));
    }

    /// <summary>Takes in a task, or records why it was refused.</summary>
    /// <param name="label">The task's label, or null when it has none.</param>
    /// <param name="index">The task's position in the file.</param>
    /// <param name="errors">What is wrong with the task; empty when it is fine.</param>
    /// <param name="task">The task; null when it could not be built.</param>
    public void Add(string? label, int index, List<string> errors, DraftTask? task)
    {
        var name = string.IsNullOrWhiteSpace(label) ? $"Task #{index + 1}" : label;
        if (errors.Count > 0 || task is null)
        {
            Issues.AddRange(errors.Select(error => new WorkspaceTaskIssue(name, error)));
            Rejected.Add(name);
            return;
        }

        Tasks.Add(task);
    }
}

/// <summary>
/// Turns one file format into <see cref="DraftTask"/> values. Each format has its own adapter, so a field only means what
/// its own format says it means, and a field no adapter can honour is refused by name instead of being ignored.
/// </summary>
abstract class TaskFileAdapter
{
    /// <summary>The largest task file that is read, so a stray huge file never stalls the application bar.</summary>
    public const int MaxBytes = 1024 * 1024;

    static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>The format this adapter reads.</summary>
    protected abstract WorkspaceTaskFileFormat Format { get; }

    /// <summary>The variable syntax of the format.</summary>
    protected abstract TaskVariableDialect Dialect { get; }

    /// <summary>Reads the tasks of a parsed file into the draft.</summary>
    /// <param name="root">The file's top-level value.</param>
    /// <param name="draft">Receives the tasks and problems.</param>
    protected abstract void Parse(JsonElement root, TaskFileDraft draft);

    /// <summary>Reads a task file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="root">The workspace root.</param>
    /// <returns>The tasks that can run and the problems that kept others from running.</returns>
    public WorkspaceTaskFileResult Read(string path, string root)
    {
        var draft = new TaskFileDraft();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxBytes)
            {
                draft.Fail($"The file is larger than {MaxBytes / 1024} KiB, which is too much for a task file.");
                return TaskFileBuilder.Build(Format, path, root, Dialect, draft);
            }

            using var reader = new StreamReader(stream);
            using var document = JsonDocument.Parse(reader.ReadToEnd(), Options);
            Parse(document.RootElement, draft);
        }
        catch (JsonException exception)
        {
            draft.Fail($"The file is not valid JSON: {exception.Message}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            draft.Fail($"The file cannot be read: {exception.Message}");
        }

        return TaskFileBuilder.Build(Format, path, root, Dialect, draft);
    }
}

/// <summary>Typed access to the fields of one object of a task file; every wrong type is recorded, not thrown.</summary>
/// <param name="element">The object to read.</param>
/// <param name="errors">Receives what is wrong.</param>
sealed class TaskFields(JsonElement element, List<string> errors)
{
    /// <summary>Whether the object has a field.</summary>
    /// <param name="name">The field's name.</param>
    public bool Has(string name) => element.TryGetProperty(name, out _);

    /// <summary>The raw value of a field, or null when missing.</summary>
    /// <param name="name">The field's name.</param>
    public JsonElement? Raw(string name) => element.TryGetProperty(name, out var value) ? value : null;

    /// <summary>A string field.</summary>
    /// <param name="name">The field's name.</param>
    /// <returns>The text, or null when the field is missing or not a string.</returns>
    public string? Text(string name)
    {
        if (Raw(name) is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        errors.Add($"\"{name}\" must be a string.");
        return null;
    }

    /// <summary>A true/false field.</summary>
    /// <param name="name">The field's name.</param>
    /// <returns>The flag, or null when the field is missing or not a boolean.</returns>
    public bool? Flag(string name)
    {
        if (Raw(name) is not { } value)
        {
            return null;
        }

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        errors.Add($"\"{name}\" must be true or false.");
        return null;
    }

    /// <summary>A list of strings, or one string as a list of one.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="allowSingle">Whether a lone string stands for a list of one.</param>
    /// <returns>The strings; empty when the field is missing or wrong.</returns>
    public IReadOnlyList<string> Texts(string name, bool allowSingle = false)
    {
        if (Raw(name) is not { } value)
        {
            return [];
        }

        if (allowSingle && value.ValueKind == JsonValueKind.String)
        {
            return [value.GetString()!];
        }

        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(
                static item => item.ValueKind != JsonValueKind.String))
        {
            errors.Add(allowSingle ? $"\"{name}\" must be a string or an array of strings."
                : $"\"{name}\" must be an array of strings.");
            return [];
        }

        return [.. value.EnumerateArray().Select(static item => item.GetString()!)];
    }

    /// <summary>An object whose values are all strings.</summary>
    /// <param name="name">The field's name.</param>
    /// <returns>The pairs; empty when the field is missing or wrong.</returns>
    public IReadOnlyDictionary<string, string> Map(string name)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Raw(name) is not { } value)
        {
            return map;
        }

        if (value.ValueKind != JsonValueKind.Object
            || value.EnumerateObject().Any(static pair => pair.Value.ValueKind != JsonValueKind.String))
        {
            errors.Add($"\"{name}\" must be an object whose values are strings.");
            return new Dictionary<string, string>();
        }

        foreach (var pair in value.EnumerateObject())
        {
            map[pair.Name] = pair.Value.GetString()!;
        }

        return map;
    }

    /// <summary>Whether dependencies start together (<c>parallel</c>, the default) or one after another.</summary>
    /// <param name="name">The field's name.</param>
    public bool DependsInParallel(string name)
    {
        var order = Text(name);
        if (order is null or "parallel")
        {
            return true;
        }

        if (order != "sequence")
        {
            errors.Add($"\"{name}\" must be \"parallel\" or \"sequence\".");
        }

        return false;
    }

    /// <summary>Records every field that is neither supported nor a presentation-only one the format may carry.</summary>
    /// <param name="supported">The fields the adapter reads.</param>
    /// <param name="ignored">Fields that only change how a task is shown, so dropping them changes nothing it does.</param>
    public void RejectOthers(IReadOnlySet<string> supported, IReadOnlySet<string>? ignored = null)
    {
        var unsupported = element.EnumerateObject().Select(static pair => pair.Name)
            .Where(name => !supported.Contains(name) && ignored?.Contains(name) != true).ToList();
        if (unsupported.Count > 0)
        {
            errors.Add($"Unsupported field{(unsupported.Count > 1 ? "s" : string.Empty)}: "
                       + string.Join(", ", unsupported) + ".");
        }
    }
}

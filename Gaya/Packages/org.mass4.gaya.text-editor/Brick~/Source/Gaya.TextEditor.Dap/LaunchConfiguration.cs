using System.Globalization;
using System.Text.RegularExpressions;

namespace Gaya.TextEditor.Dap;

/// <summary>One way to start or attach a debugger, as the user keeps it with the workspace: the program and how to run it, the
/// task that builds it first, and any further properties only its adapter reads.</summary>
public sealed partial class LaunchConfiguration
{
    static readonly string[] Known =
        ["name", "type", "request", "program", "args", "cwd", "env", "stopAtEntry", "preLaunchTask", "processId"];

    /// <summary>What the configuration is called in the picker.</summary>
    public string Name { get; set; } = "";

    /// <summary>The protocol type of the adapter that runs it, such as <c>coreclr</c>.</summary>
    public string Type { get; set; } = "";

    /// <summary>Either <c>launch</c> or <c>attach</c>.</summary>
    public string Request { get; set; } = "launch";

    /// <summary>The program to start; empty for an attach.</summary>
    public string Program { get; set; } = "";

    /// <summary>The program's arguments, one entry each.</summary>
    public List<string> Args { get; set; } = [];

    /// <summary>The folder to run the program in; empty for the adapter's choice.</summary>
    public string Cwd { get; set; } = "";

    /// <summary>Environment variables added for the program.</summary>
    public Dictionary<string, string> Env { get; set; } = [];

    /// <summary>Whether to stop on the program's first line.</summary>
    public bool StopAtEntry { get; set; }

    /// <summary>The id of the task to finish successfully before the adapter starts, such as a build; empty for none.</summary>
    public string PreLaunchTask { get; set; } = "";

    /// <summary>The process to attach to, a number; empty for a launch.</summary>
    public string ProcessId { get; set; } = "";

    /// <summary>Further properties for the adapter, kept as written.</summary>
    public JsonObject? Extra { get; set; }

    /// <summary>Whether the configuration attaches to a running program instead of starting one.</summary>
    [JsonIgnore]
    public bool IsAttach => string.Equals(Request, "attach", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a template, which an adapter or the workspace offers, as a configuration of an adapter.</summary>
    /// <param name="template">The template; its configuration may use the usual property names.</param>
    /// <param name="type">The adapter type used when the template does not name one.</param>
    public static LaunchConfiguration FromTemplate(DebugConfigurationTemplate template, string type)
    {
        ArgumentNullException.ThrowIfNull(template);
        var source = template.Configuration;
        var configuration = new LaunchConfiguration
        {
            Name = Text(source, "name") is { Length: > 0 } name ? name : template.Name,
            Type = Text(source, "type") is { Length: > 0 } declared ? declared : type,
            Request = Text(source, "request") is { Length: > 0 } request ? request : template.Request,
            Program = Text(source, "program"),
            Cwd = Text(source, "cwd"),
            StopAtEntry = source["stopAtEntry"]?.GetValueKind() == JsonValueKind.True,
            PreLaunchTask = Text(source, "preLaunchTask"),
            ProcessId = Text(source, "processId"),
        };
        if (source["args"] is JsonArray args)
        {
            configuration.Args = [.. args.Select(static node => node?.ToString() ?? string.Empty)];
        }

        if (source["env"] is JsonObject env)
        {
            configuration.Env = env.Where(static pair => pair.Value is not null)
                .ToDictionary(static pair => pair.Key, static pair => pair.Value!.ToString());
        }

        var extra = new JsonObject();
        foreach (var (key, value) in source.Where(
                     static pair => !Known.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)))
        {
            extra[key] = value?.DeepClone();
        }

        configuration.Extra = extra.Count > 0 ? extra : null;
        return configuration;
    }

    /// <summary>A copy that shares nothing with this configuration.</summary>
    public LaunchConfiguration Clone() => new()
    {
        Name = Name,
        Type = Type,
        Request = Request,
        Program = Program,
        Args = [.. Args],
        Cwd = Cwd,
        Env = new Dictionary<string, string>(Env),
        StopAtEntry = StopAtEntry,
        PreLaunchTask = PreLaunchTask,
        ProcessId = ProcessId,
        Extra = Extra?.DeepClone() as JsonObject,
    };

    /// <summary>The properties the adapter's <c>launch</c> or <c>attach</c> request takes, with the variables of the workspace
    /// filled in.</summary>
    /// <param name="workspaceFolder">The open folder, for <c>${workspaceFolder}</c>; empty when none is open.</param>
    /// <exception cref="InvalidOperationException">An attach names no process.</exception>
    public JsonObject ToAdapterConfiguration(string workspaceFolder)
    {
        var configuration = Extra?.DeepClone() as JsonObject ?? new JsonObject();
        configuration["name"] = Name;
        configuration["type"] = Type;
        configuration["request"] = IsAttach ? "attach" : "launch";
        Set(configuration, "program", Program);
        Set(configuration, "cwd", Cwd);
        if (Args.Count > 0)
        {
            configuration["args"] = new JsonArray([.. Args.Select(static arg => (JsonNode?)JsonValue.Create(arg))]);
        }

        if (Env.Count > 0)
        {
            configuration["env"] = new JsonObject(Env.Select(static pair =>
                KeyValuePair.Create(pair.Key, (JsonNode?)JsonValue.Create(pair.Value))));
        }

        configuration["stopAtEntry"] = StopAtEntry;
        if (IsAttach)
        {
            configuration["processId"] = int.TryParse(
                ProcessId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? id
                : throw new InvalidOperationException($"Set the process id of \"{Name}\" to attach to.");
        }

        return Substitute(configuration, workspaceFolder);
    }

    /// <summary>Replaces <c>${workspaceFolder}</c>, <c>${workspaceFolderBasename}</c>, <c>${userHome}</c>,
    /// <c>${pathSeparator}</c> and <c>${env:NAME}</c> in every string of a configuration.</summary>
    /// <param name="configuration">The configuration; a copy is returned.</param>
    /// <param name="workspaceFolder">The open folder.</param>
    public static JsonObject Substitute(JsonObject configuration, string workspaceFolder)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return (JsonObject)Walk(configuration, workspaceFolder)!;
    }

    static JsonNode? Walk(JsonNode? node, string folder) => node switch
    {
        JsonObject members => new JsonObject(
            members.Select(pair => KeyValuePair.Create(pair.Key, Walk(pair.Value, folder)))),
        JsonArray array => new JsonArray([.. array.Select(item => Walk(item, folder))]),
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(Expand(text, folder)),
        _ => node?.DeepClone(),
    };

    static string Expand(string text, string folder) => Variable().Replace(text, match => match.Groups["name"].Value
        switch
    {
        "workspaceFolder" => folder,
        "workspaceFolderBasename" => Path.GetFileName(folder.TrimEnd('/', '\\')),
        "userHome" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "pathSeparator" => Path.DirectorySeparatorChar.ToString(),
        var name when name.StartsWith("env:", StringComparison.Ordinal) =>
            Environment.GetEnvironmentVariable(name[4..]) ?? string.Empty,
        _ => match.Value,
    });

    static void Set(JsonObject configuration, string name, string value)
    {
        if (value.Length > 0)
        {
            configuration[name] = value;
        }
    }

    static string Text(JsonObject source, string name) => source[name] is JsonValue value
        && value.TryGetValue<string>(out var text) ? text : source[name] is { } other ? other.ToString() : string.Empty;

    [GeneratedRegex(@"\$\{(?<name>[^}]+)\}")]
    private static partial Regex Variable();
}

/// <summary>What the workspace keeps about debugging: its launch configurations, the selected one, the breakpoints, the exception
/// filters the user turned on and the watch expressions. The page is not shown; the Run and Debug panel edits it.</summary>
[EditorSetting("Debugging", Id = PageId, Workspace = true, Hidden = true)]
public sealed class DebugSettings
{
    /// <summary>The page's id in the settings files.</summary>
    public const string PageId = "gaya.debug";

    /// <summary>The configurations the user keeps; while there are none the adapters' suggestions are offered.</summary>
    public List<LaunchConfiguration> Configurations { get; set; } = [];

    /// <summary>The name of the configuration that starts debugging; empty for the first.</summary>
    public string Selected { get; set; } = "";

    /// <summary>The user's breakpoints.</summary>
    public List<PersistedBreakpoint> Breakpoints { get; set; } = [];

    /// <summary>The exception filters the user turned on, or null while the adapters' defaults apply.</summary>
    public List<string>? ExceptionFilters { get; set; }

    /// <summary>The expressions of the Watch panel.</summary>
    public List<string> Watches { get; set; } = [];
}

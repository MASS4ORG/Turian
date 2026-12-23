using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Dap.Tests;

/// <summary>A folder the debugger works in.</summary>
public sealed class Workspace : IWorkspaceContext
{
    public string? RootPath { get; set; } = Path.GetFullPath("workspace");

    public IReadOnlyDictionary<string, string> Properties { get; set; } = new Dictionary<string, string>();

    public event Action? Changed;

    public void Raise() => Changed?.Invoke();
}

/// <summary>A debug adapter definition whose adapter is a scripted one.</summary>
public sealed class FakeDefinition(string id = "fake") : DebugAdapterDefinition, IDebugConfigurationSource
{
    public override string Id => id;

    public override string DisplayName => "Fake debugger";

    public override IReadOnlyList<string> LanguageIds => ["fake"];

    public bool Available { get; set; } = true;

    public List<DebugConfigurationTemplate> Suggestions { get; } = [];

    public List<DebugConfigurationTemplate> Fixed { get; } = [];

    public override IReadOnlyList<DebugConfigurationTemplate> Templates => Fixed;

    public override Task<ProcessLaunch?> ResolveAsync(DebugAdapterContext context, CancellationToken cancellation) =>
        Task.FromResult(Available ? new ProcessLaunch("fake-adapter", ["--stdio"], null, null) : null);

    public Task<IReadOnlyList<DebugConfigurationTemplate>> GetConfigurationsAsync(
        DebugAdapterContext context, CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<DebugConfigurationTemplate>>([.. Suggestions]);
}

/// <summary>An adapter catalog that keeps its definitions in a list.</summary>
public sealed class Catalog : IDebugAdapterCatalog
{
    readonly List<DebugAdapterDefinition> definitions = [];

    public IReadOnlyList<DebugAdapterDefinition> All => definitions;

    public event Action? Changed;

    public IDisposable Register(DebugAdapterDefinition definition)
    {
        definitions.RemoveAll(existing => existing.Id == definition.Id);
        definitions.Add(definition);
        Changed?.Invoke();
        return new Registration(() => definitions.Remove(definition));
    }

    public DebugAdapterDefinition? ForType(string type) =>
        definitions.Find(definition => string.Equals(definition.Id, type, StringComparison.OrdinalIgnoreCase));

    public DebugAdapterDefinition? ForLanguage(string languageId) =>
        definitions.Find(definition => definition.LanguageIds.Contains(languageId));

    sealed class Registration(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }
}

/// <summary>A task catalog over a list, and an executor that records what it ran and answers as told.</summary>
public sealed class FakeTasks : ITaskCatalog, ITaskExecutor
{
    public List<WorkspaceTask> Tasks { get; } = [];

    public List<string> Ran { get; } = [];

    public TaskResult Result { get; set; } = new(0, false);

    public IReadOnlyList<ITaskProvider> All => [];

    public event Action? Changed;

    public IDisposable Register(ITaskProvider provider) => throw new NotSupportedException();

    public Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<WorkspaceTask>>([.. Tasks]);

    public Task<WorkspaceTask?> GetDefaultAsync(WorkspaceTaskGroup group, CancellationToken cancellation = default) =>
        Task.FromResult<WorkspaceTask?>(null);

    public Task<TaskResult> RunAsync(WorkspaceTask task, CancellationToken cancellation = default)
    {
        Ran.Add(task.Id);
        return Task.FromResult(Result);
    }

    public void Raise() => Changed?.Invoke();
}

/// <summary>Settings that only count what was persisted.</summary>
public sealed class FakeEditorSettings : IEditorSettings
{
    public List<string> Notified { get; } = [];

    public IReadOnlyList<SettingsPageDescriptor> Pages => [];

    public bool HasWorkspace => true;

    public bool HasPersonal => false;

    public event Action? Changed;

    public void Register(object target)
    {
    }

    public void Remove(string pageId)
    {
    }

    public string PathFor(SettingsScope scope) => string.Empty;

    public void BindWorkspace(string? projectDirectory)
    {
    }

    public void BindPersonal(string? projectId)
    {
    }

    public SettingsScope? EffectiveScope(string pageId, string member) => null;

    public IReadOnlyList<SettingsScope> ScopesHolding(string pageId, string member) => [];

    public bool TryRead(string pageId, string member, SettingsScope scope, out object? value)
    {
        value = null;
        return false;
    }

    public SettingsChange Write(string pageId, string member, SettingsScope scope, object? value) => default;

    public SettingsChange Copy(string pageId, string member, SettingsScope from, SettingsScope to) => default;

    public SettingsChange Move(string pageId, string member, SettingsScope from, SettingsScope to) => default;

    public SettingsChange Reset(string pageId, string member, SettingsScope scope) => default;

    public void Save()
    {
    }

    public void NotifyChanged(string pageId)
    {
        Notified.Add(pageId);
        Changed?.Invoke();
    }

    /// <summary>Raises the change event as if another workspace's pages were restored.</summary>
    public void RaiseChanged() => Changed?.Invoke();
}

/// <summary>A debug controller wired to a scripted adapter and recording everything it opens.</summary>
public sealed class ControllerRig : IAsyncDisposable
{
    public ControllerRig(FakeAdapter? adapter = null, bool tasks = true)
    {
        Adapter = adapter ?? FakeAdapter.Create();
        Definition = new FakeDefinition();
        Catalog.Register(Definition);
        Settings = new DebugSettings();
        Configurations = new LaunchConfigurations(Settings, Editor, Catalog, Workspace, NullLogger.Instance);
        Controller = new DebugController(Catalog, Workspace, Configurations, new BreakpointStore(), new ExceptionFilterSelection(),
            Settings, Editor, NullLogger.Instance)
        {
            Tasks = tasks ? Tasks : null,
            Executor = tasks ? Tasks : null,
            Opener = Opener,
            Shell = Shell,
            StartAdapter = (_, _) => Adapter,
        };
        Opener.CanOpenInStudio(Arg.Any<string>()).Returns(true);
        Opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(true);
    }

    public FakeAdapter Adapter { get; }

    public Catalog Catalog { get; } = new();

    public FakeDefinition Definition { get; }

    public Workspace Workspace { get; } = new();

    public DebugSettings Settings { get; }

    public FakeEditorSettings Editor { get; } = new();

    public FakeTasks Tasks { get; } = new();

    public ISourceOpener Opener { get; } = Substitute.For<ISourceOpener>();

    public IShellHost Shell { get; } = Substitute.For<IShellHost>();

    public LaunchConfigurations Configurations { get; }

    public DebugController Controller { get; }

    public static LaunchConfiguration Configuration(string name = "App") => new()
    {
        Name = name,
        Type = "fake",
        Program = "app.dll",
    };

    public async Task StartAsync(LaunchConfiguration? configuration = null) =>
        await Controller.StartAsync(configuration ?? Configuration()).WaitAsync(FakeAdapter.Patience);

    /// <summary>Starts, then has the adapter report a stop at a line of a file that exists, with one scope of two variables.</summary>
    public async Task StopAtAsync(string path, int line = 12)
    {
        Adapter.Reply("stackTrace", $$"""
            {"stackFrames":[{"id":1000,"name":"Main","source":{"name":"Program.cs","path":{{JsonSerializer.Serialize(path)}}},"line":{{line}},"column":5},
            {"id":1001,"name":"Run","line":3,"column":1}]}
            """);
        Adapter.Reply("scopes", """{"scopes":[{"name":"Locals","variablesReference":7},{"name":"Statics","variablesReference":8,"expensive":true}]}""");
        Adapter.Reply("variables", """{"variables":[{"name":"x","value":"1","type":"int"},{"name":"list","value":"List<int>","variablesReference":9}]}""");
        Adapter.On("evaluate", arguments => Task.FromResult<object?>(
            $$"""{"result":"<{{arguments.GetProperty("expression").GetString()}}>","type":"string","variablesReference":0}"""));
        await StartAsync();
        var before = Controller.Version;
        await Adapter.SendEventAsync("stopped", """{"reason":"breakpoint","threadId":1,"allThreadsStopped":true}""");
        await Until(() => Controller.SelectedFrame is not null && Controller.Scopes.Count > 0);
        Assert.True(Controller.Version > before);
    }

    public static async Task Until(Func<bool> condition, string? what = null)
    {
        var deadline = DateTime.UtcNow + FakeAdapter.Patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Never happened: {what ?? "the awaited condition"}");
            await Task.Delay(5);
        }
    }

    public async ValueTask DisposeAsync() => await Controller.DisposeAsync();
}

/// <summary>A minimal container for the singletons a plugin registers, since the tests have no container package.</summary>
public sealed class TestProvider(IServiceCollection services) : IServiceProvider, IDisposable
{
    readonly Dictionary<ServiceDescriptor, object> created = [];

    public object? GetService(Type serviceType)
    {
        if (serviceType == typeof(IServiceProvider))
        {
            return this;
        }

        if (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            var item = serviceType.GetGenericArguments()[0];
            var all = services.Where(descriptor => descriptor.ServiceType == item).Select(Create).ToArray();
            var array = Array.CreateInstance(item, all.Length);
            Array.Copy(all, array, all.Length);
            return array;
        }

        var last = services.LastOrDefault(descriptor => descriptor.ServiceType == serviceType);
        return last is null ? null : Create(last);
    }

    public void Dispose()
    {
        foreach (var instance in created.Values.OfType<IDisposable>())
        {
            instance.Dispose();
        }
    }

    object Create(ServiceDescriptor descriptor)
    {
        if (created.TryGetValue(descriptor, out var known))
        {
            return known;
        }

        var instance = descriptor.ImplementationInstance
            ?? descriptor.ImplementationFactory?.Invoke(this)
            ?? ActivatorUtilities.CreateInstance(this, descriptor.ImplementationType!);
        created[descriptor] = instance;
        return instance;
    }
}

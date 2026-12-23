namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>A workspace whose root and properties a test sets.</summary>
public sealed class TestWorkspace : IWorkspaceContext
{
    public string? RootPath { get; set; } = Path.Combine(Path.GetTempPath(), "gaya-lsp-root");

    public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

    public event Action? Changed;

    public void RaiseChanged() => Changed?.Invoke();
}

/// <summary>A definition a test scripts: where it launches, what it configures and what it saw.</summary>
public sealed class TestDefinition(string id = "test", params string[] extensions) : LanguageServerDefinition
{
    readonly TaskCompletionSource workspaceChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override string Id => id;

    public override string DisplayName => "Test server";

    public override IReadOnlyList<string> LanguageIds => ["plaintext"];

    public override IReadOnlyList<string> FileExtensions => extensions.Length == 0 ? [".txt"] : extensions;

    public ProcessLaunch? Launch { get; set; } = new("fake-server", ["--stdio"], null, null);

    public JsonNode? Options { get; set; }

    public Func<string?, JsonNode?>? Settings { get; set; }

    public Func<ILanguageServerConnection, Task>? OnInitialized { get; set; }

    /// <summary>Optional document-open synchronization supplied by a language definition.</summary>
    public Func<ILanguageServerConnection, LanguageServerDocument, Task>? OnDocumentOpened { get; set; }

    public int Resolutions { get; private set; }

    /// <summary>The workspace analysis; without one the definition cannot analyze.</summary>
    public Func<ILanguageServerConnection, CancellationToken, Task>? Analysis { get; set; }

    public Func<string, string, string, bool>? Reports { get; set; }

    public override bool CanAnalyzeWorkspace(LanguageServerContext context) => Analysis is not null;

    public override Task AnalyzeWorkspaceAsync(
        ILanguageServerConnection connection, LanguageServerContext context, CancellationToken cancellation) =>
        Analysis!(connection, cancellation);

    public override bool ReportsDiagnostic(string path, string code, string message) =>
        Reports?.Invoke(path, code, message) ?? true;

    public Task WorkspaceChanged => workspaceChanged.Task;

    public Task Initialized => initialized.Task;

    public override Task<ProcessLaunch?> ResolveAsync(LanguageServerContext context, CancellationToken cancellation)
    {
        Resolutions++;
        return Task.FromResult(Launch);
    }

    public override JsonNode? InitializationOptions(LanguageServerContext context) => Options?.DeepClone();

    public override JsonNode? Configuration(string? section, LanguageServerContext context) =>
        Settings?.Invoke(section);

    public override async Task OnInitializedAsync(
        ILanguageServerConnection connection, LanguageServerContext context, CancellationToken cancellation)
    {
        if (OnInitialized is { } hook)
        {
            await hook(connection);
        }
        initialized.TrySetResult();
    }

    public override Task OnWorkspaceChangedAsync(
        ILanguageServerConnection connection, LanguageServerContext context, CancellationToken cancellation)
    {
        workspaceChanged.TrySetResult();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task OnDocumentOpenedAsync(ILanguageServerConnection connection, LanguageServerContext context,
        LanguageServerDocument document, CancellationToken cancellation) =>
        OnDocumentOpened?.Invoke(connection, document)
        ?? base.OnDocumentOpenedAsync(connection, context, document, cancellation);
}

/// <summary>A catalog a test fills and empties.</summary>
public sealed class TestCatalog : ILanguageServerCatalog
{
    readonly List<LanguageServerDefinition> definitions = [];

    public IReadOnlyList<LanguageServerDefinition> All
    {
        get
        {
            lock (definitions)
            {
                return [.. definitions];
            }
        }
    }

    public event Action? Changed;

    public IDisposable Register(LanguageServerDefinition definition)
    {
        lock (definitions)
        {
            definitions.RemoveAll(existing => existing.Id == definition.Id);
            definitions.Add(definition);
        }
        Changed?.Invoke();
        return new Registration(this, definition);
    }

    public LanguageServerDefinition? ForExtension(string extension)
    {
        var dotted = extension.StartsWith('.') ? extension : "." + extension;
        return All.FirstOrDefault(definition =>
            definition.FileExtensions.Contains(dotted, StringComparer.OrdinalIgnoreCase));
    }

    void Remove(LanguageServerDefinition definition)
    {
        lock (definitions)
        {
            if (!definitions.Remove(definition))
            {
                return;
            }
        }
        Changed?.Invoke();
    }

    sealed class Registration(TestCatalog owner, LanguageServerDefinition definition) : IDisposable
    {
        public void Dispose() => owner.Remove(definition);
    }
}

/// <summary>A logger that remembers what it was told and lets a test wait for a line.</summary>
public sealed class ListLogger : ILogger
{
    readonly Lock gate = new();
    readonly List<(LogLevel Level, string Text)> lines = [];
    readonly List<(string Text, TaskCompletionSource Done)> waiters = [];

    public IReadOnlyList<(LogLevel Level, string Text)> Lines
    {
        get
        {
            lock (gate)
            {
                return [.. lines];
            }
        }
    }

    public bool Contains(string text) => Lines.Any(line => line.Text.Contains(text, StringComparison.Ordinal));

    public Task WaitFor(string text)
    {
        lock (gate)
        {
            if (lines.Exists(line => line.Text.Contains(text, StringComparison.Ordinal)))
            {
                return Task.CompletedTask;
            }
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add((text, done));
            return done.Task.WaitAsync(FakeServer.Patience);
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var text = formatter(state, exception);
        lock (gate)
        {
            lines.Add((logLevel, text));
            waiters.RemoveAll(waiter =>
            {
                if (!text.Contains(waiter.Text, StringComparison.Ordinal))
                {
                    return false;
                }
                waiter.Done.TrySetResult();
                return true;
            });
        }
    }
}

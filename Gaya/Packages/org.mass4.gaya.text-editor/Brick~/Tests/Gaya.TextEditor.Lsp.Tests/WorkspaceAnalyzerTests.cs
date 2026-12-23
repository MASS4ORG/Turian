namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>The workspace analysis runs its own server, maps what it publishes and always stops it.</summary>
public sealed class WorkspaceAnalyzerTests
{
    static readonly string Source = Path.Combine(Path.GetTempPath(), "gaya-lsp-root", "A.cs");

    readonly TestDefinition definition = new("test", ".cs");
    readonly TestCatalog catalog = new();
    readonly FakeServer server = new();
    readonly FakeTransportFactory transports;
    readonly WorkspaceAnalyzer analyzer;
    readonly Reports progress = new();

    public WorkspaceAnalyzerTests()
    {
        transports = new FakeTransportFactory(_ => server);
        catalog.Register(definition);
        analyzer = new WorkspaceAnalyzer(catalog, new TestWorkspace(), new ListLogger(), transports);
    }

    static JsonObject Diagnostic(int line, int severity, string message, string? code = null, string source = "a") =>
        new()
        {
            ["range"] = new JsonObject
            {
                ["start"] = new JsonObject { ["line"] = line, ["character"] = 4 },
                ["end"] = new JsonObject { ["line"] = line, ["character"] = 5 },
            },
            ["severity"] = severity,
            ["message"] = message,
            ["code"] = code,
            ["codeDescription"] = new JsonObject { ["href"] = "https://example.com/rule" },
            ["source"] = source,
        };

    Task PublishAsync(string path, params JsonNode[] diagnostics) => server.NotifyAsync(LspMethods.PublishDiagnostics,
        new JsonObject { ["uri"] = new Uri(path).AbsoluteUri, ["diagnostics"] = new JsonArray(diagnostics) });

    Task<IReadOnlyList<FileProblems>> Analyze(CancellationToken? cancellation = null) =>
        analyzer.AnalyzeAsync(progress, cancellation ?? TestContext.Current.CancellationToken);

    // The analysis is over once the client has heard a marker sent after what it waits for.
    async Task PublishAndHearAsync(ILanguageServerConnection connection, Func<Task> publish)
    {
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = connection.OnNotification("test/done", _ => heard.TrySetResult());
        await publish();
        await server.NotifyAsync("test/done", null);
        await heard.Task.WaitAsync(FakeServer.Patience);
    }

    void AssertStopped()
    {
        Assert.True(Assert.Single(transports.Started).Transport.Killed);
        Assert.Single(server.Of(LspMethods.Exit));
    }

    [Fact]
    public async Task MapsFiltersAndDeduplicatesTheLastPublishOfEveryFile()
    {
        var clean = Path.Combine(Path.GetDirectoryName(Source)!, "Clean.cs");
        definition.Settings = _ => new JsonObject();
        definition.Reports = static (_, code, _) => code != "SKIP";
        definition.Analysis = (connection, _) => PublishAndHearAsync(connection, async () =>
        {
            await server.RequestAsync(LspMethods.RegisterCapability, new JsonObject
            {
                ["registrations"] = new JsonArray(new JsonObject
                {
                    ["id"] = "1",
                    ["method"] = LspMethods.DidChangeConfiguration,
                }),
            });
            await server.NotifyAsync(LspMethods.Progress, new JsonObject
            {
                ["token"] = "load",
                ["value"] = new JsonObject { ["kind"] = "report", ["message"] = "Loading", ["percentage"] = 50 },
            });
            await server.NotifyAsync(LspMethods.Progress, new JsonObject
            {
                ["token"] = "load",
                ["value"] = new JsonObject { ["kind"] = "end" },
            });
            await PublishAsync(Source, Diagnostic(9, 1, "stale"));
            await PublishAsync(Source,
                Diagnostic(0, 2, "First line\nsecond", "CS1", "net10"),
                Diagnostic(0, 2, "First line\nsecond", "CS1", "net11"),
                Diagnostic(1, 3, "Note"),
                Diagnostic(2, 4, "Hint", "H1"),
                Diagnostic(3, 1, "Generated", "SKIP"));
            await PublishAsync(clean, Diagnostic(0, 4, "Only a hint"));
        });

        var file = Assert.Single(await Analyze());

        Assert.Equal(Source, file.Path);
        Assert.Equal(
            [
                new Problem(EditorSeverity.Warning, "First line", 1, 5)
                {
                    Code = "CS1",
                    HelpLink = "https://example.com/rule",
                },
                new Problem(EditorSeverity.Information, "Note", 2, 5)
                {
                    HelpLink = "https://example.com/rule",
                },
            ],
            file.Problems);
        Assert.Contains(new BackgroundProgress(0.5f, "Loading"), progress.All);
        Assert.Equal(new BackgroundProgress(null, "Analyzing"), progress.All[^1]);
        Assert.Empty(server.Of(LspMethods.DidChangeConfiguration));
        Assert.Single(server.Of(LspMethods.Shutdown));
        AssertStopped();
    }

    [Fact]
    public async Task AFailedAnalysisStopsTheServer()
    {
        definition.Analysis = static (_, _) => Task.FromException(new TimeoutException("too slow"));

        await Assert.ThrowsAsync<TimeoutException>(() => Analyze());

        AssertStopped();
    }

    [Fact]
    public async Task ACancelledAnalysisStopsTheServer()
    {
        using var cancel = new CancellationTokenSource();
        definition.Analysis = async (_, token) =>
        {
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Analyze(cancel.Token));

        AssertStopped();
    }

    [Fact]
    public async Task DisposingCancelsARunningAnalysis()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        definition.Analysis = (_, token) =>
        {
            started.SetResult();
            return Task.Delay(Timeout.Infinite, token);
        };
        var run = Analyze();
        await started.Task.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        await analyzer.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        AssertStopped();
    }

    [Fact]
    public async Task AServerThatDiesFailsTheAnalysisPromptly()
    {
        definition.Analysis = (_, token) =>
        {
            server.Crash();
            return Task.Delay(Timeout.Infinite, token);
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Analyze().WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken));

        Assert.Contains("stopped during the analysis", error.Message, StringComparison.Ordinal);
        Assert.True(Assert.Single(transports.Started).Transport.Killed);
    }

    [Fact]
    public async Task AnUnavailableServerSaysSo()
    {
        definition.Analysis = static (_, _) => Task.CompletedTask;
        definition.Launch = null;

        Assert.True(analyzer.CanAnalyze);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Analyze());

        Assert.Contains("unavailable", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingToAnalyzeWithoutADefinitionThatCan()
    {
        Assert.False(analyzer.CanAnalyze);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Analyze());
        Assert.Empty(transports.Started);
    }

    sealed class Reports : IProgress<BackgroundProgress>
    {
        readonly List<BackgroundProgress> all = [];

        public IReadOnlyList<BackgroundProgress> All
        {
            get
            {
                lock (all)
                {
                    return [.. all];
                }
            }
        }

        public void Report(BackgroundProgress value)
        {
            lock (all)
            {
                all.Add(value);
            }
        }
    }
}

using System.Collections.Concurrent;

namespace Gaya.TextEditor.Lsp;

/// <summary>Finds the problems of every file of the open folder with a server started for that alone and stopped
/// afterwards, so the editing session is not disturbed.</summary>
public sealed class WorkspaceAnalyzer(ILanguageServerCatalog catalog, IWorkspaceContext workspace, ILogger logger,
    IServerTransportFactory transports, LanguageClientOptions? options = null)
    : IWorkspaceProblemSource, IAsyncDisposable
{
    readonly LanguageClientOptions options = options ?? new LanguageClientOptions();
    readonly CancellationTokenSource stopping = new();
    readonly ConcurrentDictionary<Task, bool> running = new();

    LanguageServerContext Context => new(workspace, logger);

    /// <inheritdoc />
    public bool CanAnalyze => workspace.RootPath is not null && Analyzable(Context).Any();

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileProblems>> AnalyzeAsync(IProgress<BackgroundProgress> progress,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(progress);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, stopping.Token);
        var run = RunAsync(progress, linked.Token);
        running[run] = true;
        try
        {
            return await run.ConfigureAwait(false);
        }
        finally
        {
            running.TryRemove(run, out _);
        }
    }

    /// <summary>Cancels the running analyses and waits until their servers are stopped.</summary>
    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(running.Keys).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    IEnumerable<LanguageServerDefinition> Analyzable(LanguageServerContext context) =>
        catalog.All.Where(definition => definition.CanAnalyzeWorkspace(context));

    async Task<IReadOnlyList<FileProblems>> RunAsync(IProgress<BackgroundProgress> progress,
        CancellationToken cancellation)
    {
        var context = Context;
        List<LanguageServerDefinition> definitions = workspace.RootPath is null ? [] : [.. Analyzable(context)];
        if (definitions.Count == 0)
        {
            throw new InvalidOperationException("Nothing in the open folder can be analyzed.");
        }

        var found = new Dictionary<string, List<Problem>>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            var published = await CollectAsync(definition, context, progress, cancellation).ConfigureAwait(false);
            foreach (var (path, diagnostics) in published)
            {
                if (!found.TryGetValue(path, out var problems))
                {
                    found[path] = problems = [];
                }
                problems.AddRange(Map(definition, path, diagnostics));
            }
        }

        return
        [
            .. found.Where(static entry => entry.Value.Count > 0).Select(static entry => new FileProblems(entry.Key,
                [.. entry.Value.DistinctBy(static problem =>
                    (problem.Line, problem.Column, problem.Code, problem.Message))])),
        ];
    }

    static IEnumerable<Problem> Map(LanguageServerDefinition definition, string path,
        IEnumerable<LspDiagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            var severity = DiagnosticMapper.Severity(diagnostic.Severity);
            if (severity == EditorSeverity.Hint
                || !definition.ReportsDiagnostic(path, diagnostic.CodeText, diagnostic.Message))
            {
                continue;
            }

            var message = diagnostic.Message.AsSpan().Trim();
            var end = message.IndexOfAny('\r', '\n');
            yield return new Problem(severity, (end < 0 ? message : message[..end]).ToString(),
                diagnostic.Range.Start.Line + 1, diagnostic.Range.Start.Character + 1)
            {
                Code = diagnostic.CodeText,
                HelpLink = diagnostic.CodeDescription?.Href,
            };
        }
    }

    /// <summary>Runs one server over the whole folder and returns the last diagnostics it published per file.</summary>
    async Task<IReadOnlyDictionary<string, List<LspDiagnostic>>> CollectAsync(LanguageServerDefinition definition,
        LanguageServerContext context, IProgress<BackgroundProgress> progress, CancellationToken cancellation)
    {
        var name = definition.DisplayName;
        progress.Report(new BackgroundProgress(null, $"Starting {name}"));
        var launch = await definition.ResolveAsync(context, cancellation).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The language server {name} is unavailable; see the log.");
        await using var transport = await transports
            .StartAsync(launch, line => logger.LogDebug("[{Server} stderr] {Line}", name, line), cancellation)
            .ConfigureAwait(false);
        await using var connection = new JsonRpcConnection(transport.Input, transport.Output, null,
            message => logger.LogDebug("[{Server}] {Message}", name, message));
        var server = new AnalysisConnection(connection, logger);
        var published = new ConcurrentDictionary<string, List<LspDiagnostic>>(StringComparer.Ordinal);
        using var diagnosticsListener = server.OnNotification(LspMethods.PublishDiagnostics, element =>
        {
            if (element?.Deserialize(LspJsonContext.Default.PublishDiagnosticsParams) is { } wave
                && FileUris.ToPath(wave.Uri) is { } path)
            {
                published[path] = wave.Diagnostics;
            }
        });
        using var progressListener = server.OnNotification(LspMethods.Progress,
            element => ReportProgress(element, progress));
        // No configuration is pushed on registration: the definition's analysis sends its own.
        ServerConversation.AnswerRequests(connection, definition, context, static _ => { }, static _ => { });
        connection.Start();
        try
        {
            await InitializeAsync(connection, definition, context, cancellation).ConfigureAwait(false);
            await AnalyzeAsync(connection, transport, server, definition, context, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or JsonRpcException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                $"The language server {name} failed during the analysis: {error.Message}", error);
        }
        finally
        {
            await ServerConversation.StopAsync(connection, transport, name, options, logger).ConfigureAwait(false);
        }
        return published;
    }

    async Task InitializeAsync(JsonRpcConnection connection, LanguageServerDefinition definition,
        LanguageServerContext context, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(options.InitializeTimeout);
        try
        {
            await connection.RequestAsync<InitializeResult>(LspMethods.Initialize,
                ServerConversation.InitializeParams(definition, context), limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException($"The language server {definition.DisplayName} did not start in time.");
        }
        await connection.NotifyAsync(LspMethods.Initialized, new JsonObject(), cancellation).ConfigureAwait(false);
    }

    static async Task AnalyzeAsync(JsonRpcConnection connection, IServerTransport transport,
        ILanguageServerConnection server, LanguageServerDefinition definition, LanguageServerContext context,
        CancellationToken cancellation)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var analysis = definition.AnalyzeWorkspaceAsync(server, context, work.Token);
        var first = await Task.WhenAny(analysis, connection.Completion, transport.Exited).ConfigureAwait(false);
        if (first == analysis)
        {
            await analysis.ConfigureAwait(false);
            return;
        }

        await work.CancelAsync().ConfigureAwait(false);
        await analysis.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        cancellation.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            $"The language server {definition.DisplayName} stopped during the analysis.");
    }

    // The percentage covers loading only; once that work ends, how long the analysis takes is unknown.
    static void ReportProgress(JsonElement? element, IProgress<BackgroundProgress> progress)
    {
        if (element?.Deserialize(LspJsonContext.Default.ProgressParams) is not { Value.ValueKind: JsonValueKind.Object } step
            || step.Value.Deserialize(LspJsonContext.Default.WorkDoneProgress) is not { } value)
        {
            return;
        }

        if (value.Kind == "end")
        {
            progress.Report(new BackgroundProgress(null, "Analyzing"));
        }
        else if (value.Kind is "begin" or "report")
        {
            progress.Report(new BackgroundProgress(value.Percentage / 100f, value.Message ?? value.Title ?? string.Empty));
        }
    }
}

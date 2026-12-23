namespace Gaya.TextEditor.Lsp;

public sealed partial class LspDocument
{
    /// <summary>The editor's language services with the providers this document supplies in place of the ones it knows
    /// how to replace (diagnostics, completion, hover, signature help, folding, highlights, inlay hints, formatting,
    /// semantic tokens and, with an edit applier, rename and code actions); the rest, such as the highlighter,
    /// stays.</summary>
    public LanguageServices Apply(LanguageServices current) => current with
    {
        Diagnostics = new LspDiagnosticsProvider(this),
        Completion = new LspCompletionProvider(this, current.Completion),
        Hover = new LspHoverProvider(this),
        SignatureHelp = new LspSignatureHelpProvider(this),
        Folding = new LspFoldingProvider(this, current.Folding),
        Highlights = new LspHighlightProvider(this),
        InlayHints = new LspInlayHintProvider(this),
        Formatting = new LspFormattingProvider(this),
        SemanticTokens = new LspSemanticTokensProvider(this),
        Rename = applier is null ? current.Rename : new LspRenameProvider(this),
        CodeActions = applier is null ? current.CodeActions : new LspCodeActionProvider(this),
    };

    /// <summary>Lists the document's symbols for the Outline panel.</summary>
    public IOutlineProvider Outline => new LspOutlineProvider(this);

    /// <summary>What the running server supports, or null while none holds this document open.</summary>
    internal ServerFeatures? Features => session is { IsClosed: false } active ? active.Features : null;

    /// <summary>Sends a request in order behind the changes already queued; null when the document is not open, the
    /// version is already behind, or the server answered with null or an error.</summary>
    internal async Task<JsonElement?> RequestAsync(
        int snapshotVersion, string method, object parameters, CancellationToken cancellation) =>
        (await RequestWithErrorAsync(snapshotVersion, method, parameters, cancellation).ConfigureAwait(false)).Result;

    /// <summary>Like <see cref="RequestAsync"/>, but also says why the server refused: its error message.</summary>
    internal Task<ServerAnswer> RequestWithErrorAsync(
        int snapshotVersion, string method, object parameters, CancellationToken cancellation)
    {
        if (session is null || snapshotVersion < LatestVersion)
        {
            return Task.FromResult(default(ServerAnswer));
        }
        var answer = new TaskCompletionSource<ServerAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.Writer.TryWrite(() => Send(snapshotVersion, method, parameters, cancellation, answer)))
        {
            answer.TrySetResult(default);
        }
        return answer.Task;
    }

    ValueTask Send(int snapshotVersion, string method, object parameters, CancellationToken cancellation,
        TaskCompletionSource<ServerAnswer> answer)
    {
        if (cancellation.IsCancellationRequested)
        {
            answer.TrySetCanceled(cancellation);
        }
        else if (session is not { IsClosed: false } active || snapshotVersion < sentVersion)
        {
            answer.TrySetResult(default);
        }
        else
        {
            _ = Forward(active.Connection.RequestAsync(method, parameters, cancellation), answer);
        }
        return ValueTask.CompletedTask;
    }

    static async Task Forward(Task<JsonElement> pending, TaskCompletionSource<ServerAnswer> answer)
    {
        try
        {
            var result = await pending.ConfigureAwait(false);
            answer.TrySetResult(new ServerAnswer(result.ValueKind == JsonValueKind.Null ? null : result, null));
        }
        catch (OperationCanceledException error)
        {
            answer.TrySetCanceled(error.CancellationToken);
        }
        catch (JsonRpcException error)
        {
            answer.TrySetResult(new ServerAnswer(null, error.Message));
        }
        catch (Exception error)
        {
            answer.TrySetException(error);
        }
    }

    internal void OnDiagnosticsPublished(PublishDiagnosticsParams published)
    {
        lock (gate)
        {
            if (disposed || published.Version < latestVersion)
            {
                return;
            }
            diagnostics = DiagnosticMapper.Map(published.Diagnostics, latestBuffer);
            diagnosticsGeneration++;
            diagnosticResultId = null;
        }
        RequestDiagnosticsRefresh();
    }

    /// <summary>The diagnostics for a snapshot: the server's pull report when it supports pulling, else the last list
    /// it pushed.</summary>
    internal async Task<IReadOnlyList<TextDiagnostic>> GetDiagnosticsAsync(
        TextSnapshot snapshot, CancellationToken cancellation)
    {
        if (Features is { SupportsPullDiagnostics: true } features)
        {
            await PullAsync(snapshot, features, cancellation).ConfigureAwait(false);
        }
        lock (gate)
        {
            var length = snapshot.Buffer.Length;
            return [.. diagnostics.Select(static item => item.Shown)
                .Where(item => item.Start >= 0 && item.Start + item.Length <= length)];
        }
    }

    async Task PullAsync(TextSnapshot snapshot, ServerFeatures features, CancellationToken cancellation)
    {
        int generation;
        string? previousResultId;
        lock (gate)
        {
            generation = ++diagnosticsGeneration;
            previousResultId = diagnosticResultId;
        }
        var request = new DocumentDiagnosticParams(
            new TextDocumentIdentifier(Uri), features.DiagnosticIdentifier, previousResultId);
        var answer = await RequestAsync(snapshot.Version, LspMethods.DocumentDiagnostic, request, cancellation)
            .ConfigureAwait(false);
        if (answer?.Deserialize(LspJsonContext.Default.DocumentDiagnosticReport) is not { } report)
        {
            return;
        }
        lock (gate)
        {
            // A push or a newer pull since the request started is newer than this answer, which is then dropped.
            if (generation != diagnosticsGeneration)
            {
                return;
            }
            diagnosticResultId = report.ResultId ?? diagnosticResultId;
            if (report.IsFull && snapshot.Version == latestVersion)
            {
                diagnostics = DiagnosticMapper.Map(report.Items ?? [], snapshot.Buffer);
            }
        }
    }
}

/// <summary>What a server answered to a request: the result, none for a null answer, and the message of the error it
/// answered with instead.</summary>
/// <param name="Result">The result; null for an answer of null, an error or no answer.</param>
/// <param name="Error">The error's message, or null when the server did not answer with one.</param>
readonly record struct ServerAnswer(JsonElement? Result, string? Error);

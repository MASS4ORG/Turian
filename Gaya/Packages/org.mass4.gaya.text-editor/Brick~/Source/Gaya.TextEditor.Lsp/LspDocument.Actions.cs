namespace Gaya.TextEditor.Lsp;

public sealed partial class LspDocument
{
    readonly IWorkspaceEditApplier? applier;
    readonly Action<string>? notice;
    CancellationTokenSource? acting;

    void OnRenameRequested(RenameRequest request) => _ = RenameAsync(request);

    void OnNoCodeActions() =>
        Tell(Features is null ? "The language server is not ready yet." : "There are no fixes here.");

    void OnCodeActionChosen(CodeActionItem item) => _ = ChooseCodeActionAsync(item);

    /// <summary>Tells the user something about the document, on the UI thread by the next <see cref="Update"/>; it is
    /// logged as well, for a host that shows nothing.</summary>
    internal void Tell(string message)
    {
        logger.LogInformation("{Uri}: {Message}", Uri, message);
        if (notice is { } show)
        {
            interfaceWork.Enqueue(() => show(message));
        }
    }

    /// <summary>The server's diagnostics for the ones the editor shows, as a code action request carries them: each at
    /// its current place, with the code and data the server sent; one the server never sent is made from what is
    /// shown.</summary>
    internal List<LspDiagnostic> ServerDiagnosticsFor(ITextBuffer buffer, IReadOnlyList<TextDiagnostic> shown)
    {
        MappedDiagnostic[] known;
        lock (gate)
        {
            known = [.. diagnostics];
        }

        var result = new List<LspDiagnostic>(shown.Count);
        foreach (var item in shown)
        {
            var range = new LspRange(
                LspPositions.ToPosition(buffer, item.Start), LspPositions.ToPosition(buffer, item.Start + item.Length));
            var match = known
                .Where(other => other.Shown.Severity == item.Severity && other.Shown.Message == item.Message)
                .OrderBy(other => Math.Abs(other.Shown.Start - item.Start)).Cast<MappedDiagnostic?>().FirstOrDefault();
            result.Add(match is { } found
                ? found.Source with { Range = range }
                : new LspDiagnostic(range, Severity(item.Severity), null, null, null, item.Message));
        }

        return result;
    }

    /// <summary>Renames a symbol: asks the server for the edit and applies it to every file it names as one step per
    /// open document. A server's error, an answer without an edit and an edit the editor refuses are shown to the
    /// user, and text that changed meanwhile drops the answer.</summary>
    internal async Task RenameAsync(RenameRequest request)
    {
        if (applier is null || Features is not { SupportsRename: true })
        {
            return;
        }

        var version = state.Document.Version;
        var position = LspPositions.ToPosition(state.Document.Buffer, request.Offset);
        var source = StartAction();
        try
        {
            var parameters = new RenameParams(new TextDocumentIdentifier(Uri), position, request.NewName);
            var answer = await RequestWithErrorAsync(version, LspMethods.Rename, parameters, source.Token)
                .ConfigureAwait(false);
            if (source.IsCancellationRequested)
            {
                return;
            }

            if (answer.Error is { } error)
            {
                Tell($"Rename failed: {error}");
            }
            else if (version != LatestVersion)
            {
                Tell("The text changed while the server was renaming. Rename again.");
            }
            else if (answer.Result?.Deserialize(LspJsonContext.Default.WorkspaceEdit) is not { } edit)
            {
                Tell("The server could not rename this symbol.");
            }
            else
            {
                _ = await ApplyEditAsync(edit, "Rename", "Rename failed", source.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer rename or code action replaced this one.
        }
        catch (JsonException error)
        {
            Tell($"Rename failed: the server's answer was not an edit ({error.Message})");
        }
        catch (Exception error)
        {
            logger.LogError(error, "Renaming in {Uri} failed", Uri);
        }
    }

    /// <summary>Runs a code action the user chose: resolves it when the server defers its edit, applies the edit as
    /// one undo step per open document and then runs its command.</summary>
    internal async Task ChooseCodeActionAsync(CodeActionItem item)
    {
        if (applier is null || item.Tag is not CodeAction chosen || Features is not { } features)
        {
            return;
        }

        var version = state.Document.Version;
        var source = StartAction();
        try
        {
            var action = chosen.Edit is null && features.ResolvesCodeActions
                ? await ResolveAsync(chosen, version, source.Token).ConfigureAwait(false)
                : chosen;
            if (action is null || source.IsCancellationRequested)
            {
                return;
            }

            if (version != LatestVersion)
            {
                Tell($"{item.Title}: the text changed meanwhile. Choose the action again.");
            }
            else if (action.Edit is null
                     || await ApplyEditAsync(action.Edit, item.Title, item.Title, source.Token).ConfigureAwait(false))
            {
                await RunCommandAsync(action.Command, item.Title, source.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer rename or code action replaced this one.
        }
        catch (Exception error)
        {
            logger.LogError(error, "Running the code action '{Title}' in {Uri} failed", item.Title, Uri);
        }
    }

    // The server's completed action: what it resolved over what it offered; null when it refused.
    async Task<CodeAction?> ResolveAsync(CodeAction action, int version, CancellationToken cancellation)
    {
        var answer = await RequestWithErrorAsync(version, LspMethods.CodeActionResolve, action, cancellation)
            .ConfigureAwait(false);
        if (answer.Error is { } error)
        {
            Tell($"{action.Title} failed: {error}");
            return null;
        }

        return answer.Result?.Deserialize(LspJsonContext.Default.CodeAction) is { } resolved
            ? resolved with { Edit = resolved.Edit ?? action.Edit, Command = resolved.Command ?? action.Command }
            : action;
    }

    async Task RunCommandAsync(LspCommand? command, string title, CancellationToken cancellation)
    {
        if (command is null)
        {
            return;
        }

        if (Features is not { SupportsExecuteCommand: true })
        {
            Tell($"{title}: the server does not run commands.");
            return;
        }

        List<JsonElement>? arguments = command.Arguments is { ValueKind: JsonValueKind.Array } list
            ? [.. list.EnumerateArray()]
            : null;
        var answer = await RequestWithErrorAsync(LatestVersion, LspMethods.ExecuteCommand,
            new ExecuteCommandParams(command.Command, arguments), cancellation).ConfigureAwait(false);
        if (answer.Error is { } error)
        {
            Tell($"{title} failed: {error}");
        }
    }

    async Task<bool> ApplyEditAsync(WorkspaceEdit edit, string label, string failure, CancellationToken cancellation)
    {
        var result = await applier!.ApplyAsync(WorkspaceEditMapper.ToRequest(edit, label), cancellation)
            .ConfigureAwait(false);
        if (!result.Applied)
        {
            Tell($"{failure}: {result.FailureReason}");
        }

        return result.Applied;
    }

    CancellationTokenSource StartAction()
    {
        var source = new CancellationTokenSource();
        Interlocked.Exchange(ref acting, source)?.Cancel();
        return source;
    }

    static LspSeverity Severity(EditorSeverity severity) => severity switch
    {
        EditorSeverity.Warning => LspSeverity.Warning,
        EditorSeverity.Information => LspSeverity.Information,
        EditorSeverity.Hint => LspSeverity.Hint,
        _ => LspSeverity.Error,
    };
}

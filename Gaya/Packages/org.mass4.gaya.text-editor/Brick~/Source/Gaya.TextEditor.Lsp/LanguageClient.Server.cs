using System.Collections.Concurrent;

namespace Gaya.TextEditor.Lsp;

public sealed partial class LanguageClient
{
    const string WorkspaceFoldersMethod = "workspace/workspaceFolders";

    readonly Dictionary<string, List<Action<JsonElement?>>> notificationHandlers = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, string> progressTitles = new(StringComparer.Ordinal);

    /// <summary>Raised on any thread when the server asks to show a message (<c>window/showMessage</c>).</summary>
    public event Action<ShowMessageParams>? MessageShown;

    /// <summary>Raised on any thread for each step of the work the server reports (<c>$/progress</c>).</summary>
    public event Action<ServerProgress>? ProgressReported;

    /// <summary>Answers <c>window/showMessageRequest</c> with the chosen action, or null for none; without it the
    /// answer is null.</summary>
    public Func<ShowMessageRequestParams, CancellationToken, Task<MessageActionItem?>>? ShowMessageRequestHandler
    {
        get;
        set;
    }

    /// <summary>Answers <c>workspace/applyEdit</c>; without it the edit is reported as not applied.</summary>
    public Func<ApplyWorkspaceEditParams, CancellationToken, Task<ApplyWorkspaceEditResult>>? ApplyEditHandler
    {
        get;
        set;
    }

    /// <inheritdoc />
    public async Task<JsonElement?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellation)
    {
        var connection = RequireSession().Connection;
        var result = await connection.RequestAsync(method, parameters, cancellation).ConfigureAwait(false);
        return result.ValueKind == JsonValueKind.Null ? null : result;
    }

    /// <inheritdoc />
    public Task NotifyAsync(string method, JsonNode? parameters) =>
        RequireSession().Connection.NotifyAsync(method, parameters);

    /// <inheritdoc />
    public IDisposable OnNotification(string method, Action<JsonElement?> handler)
    {
        LspSession? session;
        lock (gate)
        {
            if (!notificationHandlers.TryGetValue(method, out var handlers))
            {
                notificationHandlers[method] = handlers = [];
            }
            handlers.Add(handler);
            session = current;
        }
        session?.Connection.OnNotification(method, element => Dispatch(method, element));
        return new Subscription(() =>
        {
            lock (gate)
            {
                notificationHandlers[method].Remove(handler);
            }
        });
    }

    /// <summary>Tells the server of files written while no document had them open (<c>workspace/didChangeWatchedFiles</c>),
    /// the ones its registered watchers name; a server that registered none hears nothing.</summary>
    internal async Task NotifyWatchedFilesAsync(IReadOnlyList<WrittenFile> files)
    {
        LspSession? session;
        lock (gate)
        {
            session = ready;
        }
        if (session is not { IsClosed: false })
        {
            return;
        }

        var events = new List<FileEvent>();
        foreach (var file in files)
        {
            var type = file.Created ? FileChangeType.Created : FileChangeType.Changed;
            if (session.Features.Watches(file.Path, type))
            {
                events.Add(new FileEvent(FileUris.FromPath(file.Path), type));
            }
        }
        if (events.Count == 0)
        {
            return;
        }

        try
        {
            await session.Connection.NotifyAsync(LspMethods.DidChangeWatchedFiles,
                new DidChangeWatchedFilesParams(events)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or JsonRpcException)
        {
            logger.LogWarning("The changed files were not sent to {Server}: {Reason}", definition.DisplayName,
                error.Message);
        }
    }

    LspSession RequireSession()
    {
        lock (gate)
        {
            return current
                ?? throw new InvalidOperationException($"The language server {definition.DisplayName} is not running");
        }
    }

    void Dispatch(string method, JsonElement element)
    {
        Action<JsonElement?>[] handlers;
        lock (gate)
        {
            handlers = [.. notificationHandlers[method]];
        }
        foreach (var handler in handlers)
        {
            try
            {
                handler(element.ValueKind == JsonValueKind.Null ? null : element);
            }
            catch (Exception error)
            {
                logger.LogError(error, "A handler of {Method} failed", method);
            }
        }
    }

    void SubscribeBuiltIns()
    {
        Subscribe(
            LspMethods.PublishDiagnostics, LspJsonContext.Default.PublishDiagnosticsParams, OnDiagnosticsPublished);
        Subscribe(LspMethods.ShowMessage, LspJsonContext.Default.ShowMessageParams, OnShowMessage);
        Subscribe(LspMethods.LogMessage, LspJsonContext.Default.ShowMessageParams, OnLogMessage);
        Subscribe(LspMethods.Progress, LspJsonContext.Default.ProgressParams, OnProgress);
    }

    void Subscribe<T>(string method, JsonTypeInfo<T> type, Action<T> handler)
        where T : class =>
        OnNotification(method, element =>
        {
            if (element is { } value && value.Deserialize(type) is { } parameters)
            {
                handler(parameters);
            }
        });

    void RegisterHandlers(LspSession session)
    {
        var connection = session.Connection;
        string[] methods;
        lock (gate)
        {
            methods = [.. notificationHandlers.Keys];
        }
        foreach (var method in methods)
        {
            connection.OnNotification(method, element => Dispatch(method, element));
        }
        connection.OnRequest<ConfigurationParams>(LspMethods.Configuration, AnswerConfiguration);
        connection.OnRequest<ShowMessageRequestParams>(LspMethods.ShowMessageRequest, AnswerShowMessageRequest);
        connection.OnRequest<WorkDoneProgressCreateParams>(LspMethods.WorkDoneProgressCreate, AcceptProgress);
        connection.OnRequest<RegistrationParams>(LspMethods.RegisterCapability,
            (registrations, _) => Task.FromResult(Register(session, registrations)));
        connection.OnRequest<UnregistrationParams>(LspMethods.UnregisterCapability, (unregistrations, _) =>
        {
            unregistrations.Unregisterations.ForEach(entry => session.Features.Unregister(entry.Id));
            return Task.FromResult<object?>(null);
        });
        connection.OnRequest<ApplyWorkspaceEditParams>(LspMethods.ApplyEdit, AnswerApplyEdit);
        connection.OnRequest(WorkspaceFoldersMethod, (_, _) => Task.FromResult<object?>(WorkspaceFolderList()));
        connection.OnRequest(LspMethods.DiagnosticRefresh, (_, _) =>
        {
            RefreshDiagnostics();
            return Task.FromResult<object?>(null);
        });
        connection.OnRequest(LspMethods.SemanticTokensRefresh, (_, _) =>
        {
            RefreshSemanticTokens();
            return Task.FromResult<object?>(null);
        });
    }

    Task<object?> AnswerConfiguration(ConfigurationParams request, CancellationToken cancellation)
    {
        var answers = new JsonArray();
        foreach (var item in request.Items)
        {
            answers.Add(definition.Configuration(item.Section, context)?.DeepClone());
        }
        return Task.FromResult<object?>(answers);
    }

    async Task<object?> AnswerShowMessageRequest(ShowMessageRequestParams request, CancellationToken cancellation)
    {
        Log(request.Type, request.Message);
        if (ShowMessageRequestHandler is not { } handler)
        {
            return null;
        }
        return await handler(request, cancellation).ConfigureAwait(false);
    }

    static Task<object?> AcceptProgress(WorkDoneProgressCreateParams request, CancellationToken cancellation) =>
        Task.FromResult<object?>(null);

    async Task<object?> AnswerApplyEdit(ApplyWorkspaceEditParams request, CancellationToken cancellation)
    {
        if (ApplyEditHandler is not { } handler)
        {
            return new ApplyWorkspaceEditResult(false, "The editor does not apply edits requested by the server");
        }
        return await handler(request, cancellation).ConfigureAwait(false);
    }

    object? Register(LspSession session, RegistrationParams request)
    {
        foreach (var registration in request.Registrations)
        {
            session.Features.Register(registration);
            if (registration.Method == LspMethods.DidChangeConfiguration)
            {
                _ = SendConfigurationAsync(session);
            }
        }
        return null;
    }

    JsonArray? WorkspaceFolderList()
    {
        if (workspace.RootPath is not { } root)
        {
            return null;
        }
        return [new JsonObject { ["uri"] = FileUris.FromPath(root), ["name"] = FolderName(root) }];
    }

    void OnShowMessage(ShowMessageParams message)
    {
        Log(message.Type, message.Message);
        MessageShown?.Invoke(message);
    }

    void OnLogMessage(ShowMessageParams message) => Log(message.Type, message.Message);

    void Log(MessageType type, string message) => logger.Log(
        type switch
        {
            MessageType.Error => LogLevel.Error,
            MessageType.Warning => LogLevel.Warning,
            MessageType.Info => LogLevel.Information,
            _ => LogLevel.Debug,
        },
        "[{Server}] {Message}",
        definition.DisplayName,
        message);

    void OnProgress(ProgressParams progress)
    {
        var token = progress.Token.ValueKind == JsonValueKind.String
            ? progress.Token.GetString()!
            : progress.Token.GetRawText();
        var value = progress.Value.ValueKind == JsonValueKind.Object
            ? progress.Value.Deserialize(LspJsonContext.Default.WorkDoneProgress)
            : null;
        if (value?.Kind is not ("begin" or "report" or "end"))
        {
            return;
        }
        if (value.Kind == "begin" && value.Title is { } title)
        {
            progressTitles[token] = title;
        }
        var known = progressTitles.TryGetValue(token, out var remembered) ? remembered : value.Title;
        if (value.Kind == "end")
        {
            progressTitles.TryRemove(token, out _);
        }
        ProgressReported?.Invoke(new ServerProgress(token, value.Kind, known, value.Message, value.Percentage));
    }

    void RefreshDiagnostics()
    {
        List<LspDocument> attached;
        lock (gate)
        {
            attached = [.. documents.Values];
        }
        attached.ForEach(static document => document.RequestDiagnosticsRefresh());
    }

    void RefreshSemanticTokens()
    {
        List<LspDocument> attached;
        lock (gate)
        {
            attached = [.. documents.Values];
        }
        attached.ForEach(static document => document.RequestSemanticTokensRefresh());
    }

    void OnDiagnosticsPublished(PublishDiagnosticsParams published)
    {
        LspDocument? document;
        lock (gate)
        {
            documents.TryGetValue(published.Uri, out document);
        }
        document?.OnDiagnosticsPublished(published);
    }

    void OnWorkspaceChanged()
    {
        LspSession? session;
        lock (gate)
        {
            session = current;
        }
        if (session is not null)
        {
            _ = Task.Run(() => HandleWorkspaceChangedAsync(session));
        }
    }

    async Task HandleWorkspaceChangedAsync(LspSession session)
    {
        try
        {
            await definition.OnWorkspaceChangedAsync(this, context, stopping.Token).ConfigureAwait(false);
            await SendConfigurationAsync(session).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(
                error, "The language server {Server} failed to take in the workspace change", definition.DisplayName);
        }
    }

    async Task SendConfigurationAsync(LspSession session)
    {
        try
        {
            if (definition.Configuration(null, context) is { } settings && !session.IsClosed)
            {
                await session.Connection.NotifyAsync(LspMethods.DidChangeConfiguration,
                    new DidChangeConfigurationParams(FileUris.ToElement(settings))).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or JsonRpcException)
        {
            logger.LogWarning(
                "The settings of {Server} were not sent: {Reason}", definition.DisplayName, error.Message);
        }
    }

    sealed class Subscription : IDisposable
    {
        Action? remove;

        public Subscription(Action remove) => this.remove = remove;

        public void Dispose() => Interlocked.Exchange(ref remove, null)?.Invoke();
    }
}

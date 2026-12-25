namespace Gaya.TextEditor.Lsp;

/// <summary>What every conversation with a language server shares: the initialize parameters, the answers to the
/// server's requests and its shutdown.</summary>
static class ServerConversation
{
    const string WorkspaceFoldersMethod = "workspace/workspaceFolders";

    /// <summary>The parameters of <c>initialize</c> for a definition in the open folder.</summary>
    public static InitializeParams InitializeParams(
        LanguageServerDefinition definition, LanguageServerContext context)
    {
        var root = context.Workspace.RootPath;
        var rootUri = root is null ? null : FileUris.FromPath(root);
        var folders = rootUri is null ? null : new List<WorkspaceFolder> { new(rootUri, FolderName(root!)) };
        var initialization = definition.InitializationOptions(context);
        return new InitializeParams(
            Environment.ProcessId,
            new ClientInfo("Gaya", typeof(LanguageClient).Assembly.GetName().Version?.ToString(3)),
            null,
            root,
            rootUri,
            initialization is null ? null : FileUris.ToElement(initialization),
            ClientCapabilities.Create(),
            WorkspaceFolders: folders);
    }

    /// <summary>Answers the requests that need no open document; call before the connection starts.</summary>
    public static void AnswerRequests(JsonRpcConnection connection, LanguageServerDefinition definition,
        LanguageServerContext context, Action<RegistrationParams> register, Action<UnregistrationParams> unregister)
    {
        connection.OnRequest<ConfigurationParams>(LspMethods.Configuration, (request, _) =>
        {
            var answers = new JsonArray();
            foreach (var item in request.Items)
            {
                answers.Add(definition.Configuration(item.Section, context)?.DeepClone());
            }
            return Task.FromResult<object?>(answers);
        });
        connection.OnRequest<WorkDoneProgressCreateParams>(
            LspMethods.WorkDoneProgressCreate, static (_, _) => Task.FromResult<object?>(null));
        connection.OnRequest<RegistrationParams>(LspMethods.RegisterCapability, (request, _) =>
        {
            register(request);
            return Task.FromResult<object?>(null);
        });
        connection.OnRequest<UnregistrationParams>(LspMethods.UnregisterCapability, (request, _) =>
        {
            unregister(request);
            return Task.FromResult<object?>(null);
        });
        connection.OnRequest(WorkspaceFoldersMethod,
            (_, _) => Task.FromResult<object?>(Folders(context.Workspace.RootPath)));
    }

    /// <summary>Asks the server to shut down and exit and waits a bounded time for it; disposing the transport then
    /// kills one that stayed.</summary>
    public static async Task StopAsync(JsonRpcConnection connection, IServerTransport transport, string name,
        LanguageClientOptions options, ILogger logger)
    {
        try
        {
            using var shutdown = new CancellationTokenSource(options.ShutdownTimeout);
            await connection.RequestAsync(LspMethods.Shutdown, null, shutdown.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or JsonRpcException or IOException)
        {
            logger.LogWarning("The language server {Server} did not answer shutdown: {Reason}", name, error.Message);
        }
        try
        {
            await connection.NotifyAsync(LspMethods.Exit).ConfigureAwait(false);
            await transport.Exited.WaitAsync(options.ExitTimeout).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException
            or InvalidOperationException)
        {
            logger.LogWarning("The language server {Server} did not exit; killing it", name);
        }
    }

    static JsonArray? Folders(string? root) => root is null
        ? null
        : [new JsonObject { ["uri"] = FileUris.FromPath(root), ["name"] = FolderName(root) }];

    static string FolderName(string root) =>
        Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}

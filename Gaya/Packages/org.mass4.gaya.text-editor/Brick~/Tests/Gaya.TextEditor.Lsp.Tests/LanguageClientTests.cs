namespace Gaya.TextEditor.Lsp.Tests;

public sealed class LanguageClientTests
{
    [Fact]
    public async Task TheHandshakeDeclaresTheClientAndRunsTheHookAfterInitialized()
    {
        var definition = new TestDefinition { Options = new JsonObject { ["flag"] = true } };
        await using var rig = new Rig(definition: definition);
        definition.OnInitialized = static connection =>
            connection.RequestAsync("custom/ping", null, CancellationToken.None);
        var server = await rig.StartAsync();
        await definition.Initialized.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        var initialize = Assert.Single(server.Of(LspMethods.Initialize));
        Assert.Equal(Environment.ProcessId, initialize.At("processId").GetInt32());
        Assert.Equal("Gaya", initialize.At("clientInfo.name").GetString());
        Assert.Equal(new Uri(rig.Workspace.RootPath!).AbsoluteUri, initialize.At("rootUri").GetString());
        Assert.Equal(new Uri(rig.Workspace.RootPath!).AbsoluteUri, initialize.At("workspaceFolders.0.uri").GetString());
        Assert.Equal("gaya-lsp-root", initialize.At("workspaceFolders.0.name").GetString());
        Assert.Equal("utf-16", initialize.At("capabilities.general.positionEncodings.0").GetString());
        Assert.True(initialize.At("initializationOptions.flag").GetBoolean());
        Assert.True(initialize.At("capabilities.textDocument.completion.contextSupport").GetBoolean());
        Assert.True(initialize.At("capabilities.workspace.configuration").GetBoolean());
        Assert.True(initialize.At("capabilities.textDocument").TryGetProperty("rename", out _));
        Assert.False(initialize.At("capabilities.textDocument").TryGetProperty("onTypeFormatting", out _));
        Assert.True(initialize.At("capabilities.textDocument").TryGetProperty("semanticTokens", out _));
        Assert.True(initialize.At("capabilities.textDocument").TryGetProperty("codeAction", out _));

        var order = server.Received.Select(static message => message.Method).ToList();
        Assert.True(order.IndexOf(LspMethods.Initialized) > order.IndexOf(LspMethods.Initialize));
        Assert.True(order.IndexOf("custom/ping") > order.IndexOf(LspMethods.Initialized));
    }

    [Fact]
    public async Task AClientWithoutAWorkspaceRootSendsNoFolders()
    {
        await using var rig = new Rig();
        rig.Workspace.RootPath = null;
        var server = await rig.StartAsync();
        var initialize = Assert.Single(server.Of(LspMethods.Initialize));
        Assert.Equal(JsonValueKind.Null, initialize.At("rootUri").ValueKind);
        Assert.False(initialize.Params.TryGetProperty("workspaceFolders", out _));
    }

    [Fact]
    public async Task ShutdownAsksTheServerToShutDownAndExit()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        await rig.Client.ShutdownAsync();
        await rig.Client.ShutdownAsync();

        var methods = server.Received.Select(static message => message.Method).ToList();
        Assert.Equal([LspMethods.Initialize, LspMethods.Initialized, LspMethods.Shutdown, LspMethods.Exit], methods);
        Assert.Equal(LanguageClientState.Stopped, rig.Client.State);
        Assert.True(server.Exited.IsCompleted);
    }

    [Fact]
    public async Task AServerThatIgnoresShutdownAndExitIsKilled()
    {
        var options = Rig.FastOptions() with
        {
            ShutdownTimeout = TimeSpan.FromMilliseconds(50),
            ExitTimeout = TimeSpan.FromMilliseconds(50),
        };
        await using var rig = new Rig(script: static (server, _) =>
        {
            server.ExitsOnExit = false;
            server.HandleAsync(LspMethods.Shutdown, static _ => new TaskCompletionSource<JsonNode?>().Task);
        }, options: options);
        var server = await rig.StartAsync();
        await rig.Client.ShutdownAsync();

        Assert.True(rig.Transports.Started[0].Transport.Killed);
        Assert.NotEmpty(server.Of(LspMethods.Exit));
        Assert.True(rig.Logger.Contains("did not exit"));
    }

    [Fact]
    public async Task ConfigurationRequestsAreAnsweredFromTheDefinition()
    {
        var definition = new TestDefinition
        {
            Settings = static section => section switch
            {
                "a" => new JsonObject { ["x"] = 1 },
                null => new JsonObject { ["all"] = true },
                _ => null,
            },
        };
        await using var rig = new Rig(definition: definition);
        var server = await rig.StartAsync();

        var answer = await server.RequestAsync(LspMethods.Configuration, new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["section"] = "a" },
                new JsonObject { ["section"] = "b" },
                new JsonObject()),
        });
        Assert.Equal(3, answer.GetArrayLength());
        Assert.Equal(1, answer[0].GetProperty("x").GetInt32());
        Assert.Equal(JsonValueKind.Null, answer[1].ValueKind);
        Assert.True(answer[2].GetProperty("all").GetBoolean());
    }

    [Fact]
    public async Task AWorkspaceChangeReachesTheDefinitionAndSendsTheConfiguration()
    {
        var definition = new TestDefinition { Settings = static _ => new JsonObject { ["mode"] = "fast" } };
        await using var rig = new Rig(definition: definition);
        var server = await rig.StartAsync();

        rig.Workspace.RaiseChanged();
        await definition.WorkspaceChanged.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        var change = await server.WaitFor(LspMethods.DidChangeConfiguration);
        Assert.Equal("fast", change.At("settings.mode").GetString());
    }

    [Fact]
    public async Task MessagesTheServerShowsAndLogsReachTheHostAndTheLogger()
    {
        await using var rig = new Rig();
        var shown = new TaskCompletionSource<ShowMessageParams>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.MessageShown += message => shown.TrySetResult(message);
        var server = await rig.StartAsync();

        await server.NotifyAsync(LspMethods.LogMessage, new JsonObject { ["type"] = 4, ["message"] = "logged text" });
        await server.NotifyAsync(LspMethods.ShowMessage, new JsonObject { ["type"] = 2, ["message"] = "shown text" });
        var message = await shown.Task.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        Assert.Equal(MessageType.Warning, message.Type);
        Assert.Equal("shown text", message.Message);
        await rig.Logger.WaitFor("logged text");
        Assert.Contains(
            rig.Logger.Lines, static line => line.Level == LogLevel.Warning && line.Text.Contains("shown text"));
    }

    [Fact]
    public async Task AMessageRequestIsAnsweredByTheHostOrWithNull()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        var request = new JsonObject
        {
            ["type"] = 3,
            ["message"] = "pick",
            ["actions"] = new JsonArray(new JsonObject { ["title"] = "Yes" }, new JsonObject { ["title"] = "No" }),
        };

        Assert.Equal(JsonValueKind.Null, (await server.RequestAsync(LspMethods.ShowMessageRequest, request)).ValueKind);
        rig.Client.ShowMessageRequestHandler = static (asked, _) =>
            Task.FromResult<MessageActionItem?>(asked.Actions![1]);
        var chosen = await server.RequestAsync(LspMethods.ShowMessageRequest, request);
        Assert.Equal("No", chosen.GetProperty("title").GetString());
    }

    [Fact]
    public async Task ProgressIsCreatedAndReportedWithTheTitleOfItsBeginning()
    {
        await using var rig = new Rig();
        var steps = new List<ServerProgress>();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.ProgressReported += step =>
        {
            lock (steps)
            {
                steps.Add(step);
            }
            if (step.Kind == "end")
            {
                ended.TrySetResult();
            }
        };
        var server = await rig.StartAsync();

        await server.RequestAsync(LspMethods.WorkDoneProgressCreate, new JsonObject { ["token"] = "t1" });
        await Progress(server, "begin", new JsonObject { ["title"] = "Loading", ["percentage"] = 0 });
        await Progress(server, "report", new JsonObject { ["message"] = "half", ["percentage"] = 50 });
        var partial = new JsonObject { ["items"] = 1 };
        await server.NotifyAsync(LspMethods.Progress, new JsonObject { ["token"] = "t1", ["value"] = partial });
        await Progress(server, "end", []);
        await ended.Task.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        lock (steps)
        {
            Assert.Equal(["begin", "report", "end"], steps.Select(static step => step.Kind));
            Assert.All(steps, static step => Assert.Equal("Loading", step.Title));
            Assert.Equal(50, steps[1].Percentage);
            Assert.Equal("half", steps[1].Message);
        }
    }

    [Fact]
    public async Task EditsAreNotAppliedUnlessTheHostAnswers()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        var edit = new JsonObject { ["edit"] = new JsonObject(), ["label"] = "rename" };

        var refused = await server.RequestAsync(LspMethods.ApplyEdit, edit);
        Assert.False(refused.GetProperty("applied").GetBoolean());
        rig.Client.ApplyEditHandler = static (asked, _) =>
            Task.FromResult(new ApplyWorkspaceEditResult(asked.Label == "rename"));
        var applied = await server.RequestAsync(LspMethods.ApplyEdit, edit);
        Assert.True(applied.GetProperty("applied").GetBoolean());
    }

    [Fact]
    public async Task TheServerMayAskForTheWorkspaceFoldersAndUnknownRequestsFail()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();

        var folders = await server.RequestAsync("workspace/workspaceFolders", null);
        Assert.Equal("gaya-lsp-root", folders[0].GetProperty("name").GetString());
        var unknown = await Assert.ThrowsAsync<JsonRpcException>(() => server.RequestAsync("custom/unknown", null));
        Assert.Equal(JsonRpcErrorCodes.MethodNotFound, unknown.Code);

        rig.Workspace.RootPath = null;
        Assert.Equal(JsonValueKind.Null, (await server.RequestAsync("workspace/workspaceFolders", null)).ValueKind);
    }

    [Fact]
    public async Task RegistrationsChangeWhatTheServerIsKnownToSupport()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        var features = rig.Client.Features!;
        Assert.Equal(TextDocumentSyncKind.Incremental, features.SyncKind);
        Assert.False(features.SupportsPullDiagnostics);

        await server.RequestAsync(LspMethods.RegisterCapability, new JsonObject
        {
            ["registrations"] = new JsonArray(
                Registration("1", LspMethods.DidChange, new JsonObject { ["syncKind"] = 1 }),
                Registration("2", LspMethods.DocumentDiagnostic, new JsonObject { ["identifier"] = "syntax" }),
                Registration("3", LspMethods.Completion, new JsonObject
                {
                    ["triggerCharacters"] = new JsonArray("#"),
                    ["resolveProvider"] = true,
                })),
        });
        Assert.Equal(TextDocumentSyncKind.Full, features.SyncKind);
        Assert.True(features.SupportsPullDiagnostics);
        Assert.Equal("syntax", features.DiagnosticIdentifier);
        Assert.Contains("#", features.CompletionTriggerCharacters);
        Assert.Contains(".", features.CompletionTriggerCharacters);

        await server.RequestAsync(LspMethods.UnregisterCapability, new JsonObject
        {
            ["unregisterations"] = new JsonArray(new JsonObject { ["id"] = "1", ["method"] = LspMethods.DidChange }),
        });
        Assert.Equal(TextDocumentSyncKind.Incremental, features.SyncKind);
        Assert.True(features.IsRegistered(LspMethods.DocumentDiagnostic));
    }

    [Fact]
    public async Task RegisteringConfigurationChangesSendsTheSettingsOnce()
    {
        var definition = new TestDefinition { Settings = static _ => new JsonObject { ["on"] = true } };
        await using var rig = new Rig(definition: definition);
        var server = await rig.StartAsync();

        await server.RequestAsync(LspMethods.RegisterCapability, new JsonObject
        {
            ["registrations"] = new JsonArray(Registration("c", LspMethods.DidChangeConfiguration, null)),
        });
        var change = await server.WaitFor(LspMethods.DidChangeConfiguration);
        Assert.True(change.At("settings.on").GetBoolean());
    }

    [Fact]
    public async Task TheDefinitionMaySendRequestsAndListenToNotifications()
    {
        await using var rig = new Rig(script: static (server, _) =>
            server.Handle("custom/echo", static message => new JsonObject
            {
                ["echo"] = message.At("value").GetString(),
            }));
        var heard = new List<string?>();
        var heardOnce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = rig.Client.OnNotification("custom/event", element =>
        {
            lock (heard)
            {
                heard.Add(element?.GetProperty("name").GetString());
            }
            heardOnce.TrySetResult();
        });
        var server = await rig.StartAsync();

        var echo = new JsonObject { ["value"] = "hi" };
        var result = await rig.Client.RequestAsync("custom/echo", echo, CancellationToken.None);
        Assert.Equal("hi", result!.Value.GetProperty("echo").GetString());
        Assert.Null(await rig.Client.RequestAsync("custom/nothing", null, CancellationToken.None));
        await rig.Client.NotifyAsync("custom/tell", new JsonObject { ["n"] = 2 });
        Assert.Equal(2, (await server.WaitFor("custom/tell")).At("n").GetInt32());

        await server.NotifyAsync("custom/event", new JsonObject { ["name"] = "one" });
        await heardOnce.Task.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        subscription.Dispose();
        subscription.Dispose();
        await server.NotifyAsync("custom/event", new JsonObject { ["name"] = "two" });
        await server.RequestAsync(LspMethods.WorkDoneProgressCreate, new JsonObject { ["token"] = 1 });
        lock (heard)
        {
            Assert.Equal(["one"], heard);
        }
    }

    [Fact]
    public async Task RequestsBeforeTheServerRunsFail()
    {
        await using var rig = new Rig();
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Client.NotifyAsync("custom/x", null));
    }

    [Fact]
    public async Task ADefinitionWithoutALaunchMakesTheClientUnavailable()
    {
        var definition = new TestDefinition { Launch = null };
        await using var rig = new Rig(definition: definition);
        rig.Client.Start();
        rig.Client.Start();

        Assert.False(await rig.Client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(LanguageClientState.Unavailable, rig.Client.State);
        Assert.Equal(1, definition.Resolutions);
        Assert.Equal(0, rig.Transports.Launches);
    }

    [Fact]
    public async Task AServerThatDoesNotAnswerInitializeIsGivenUpOnAndStartedAgain()
    {
        var options = Rig.FastOptions() with { InitializeTimeout = TimeSpan.FromMilliseconds(100) };
        await using var rig = new Rig(
            script: static (server, launch) => server.AnswersInitialize = launch > 1, options: options);

        rig.Client.Start();
        Assert.True(await rig.Client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(2, rig.Transports.Launches);
        Assert.True(rig.Transports.Started[0].Transport.Killed);
        Assert.True(rig.Logger.Contains("did not start"));
    }

    [Fact]
    public async Task ACrashedServerIsStartedAgainAndTheWaiterOfTheNextSessionIsReleased()
    {
        await using var rig = new Rig();
        var states = new List<LanguageClientState>();
        rig.Client.StateChanged += state =>
        {
            lock (states)
            {
                states.Add(state);
            }
        };
        var server = await rig.StartAsync();
        var second = rig.Client.WaitForSessionAsync(2, TestContext.Current.CancellationToken);

        server.Crash();
        Assert.True(await second.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(2, rig.Transports.Launches);
        Assert.Equal(LanguageClientState.Running, rig.Client.State);
        lock (states)
        {
            Assert.Contains(LanguageClientState.Restarting, states);
        }
    }

    [Fact]
    public async Task TheClientGivesUpAfterTooManyCrashes()
    {
        var attempts = 0;
        await using var rig = new Rig();
        rig.Transports.Fail = _ => ++attempts > 1 ? new InvalidOperationException("cannot start") : null;
        var server = await rig.StartAsync();

        server.Crash();
        Assert.False(await rig.Client.WaitForSessionAsync(2, TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(LanguageClientState.Failed, rig.Client.State);
        Assert.Equal(5, attempts);
        Assert.True(rig.Logger.Contains("giving up"));
    }

    [Fact]
    public async Task ShuttingDownWhileTheServerStartsEndsIt()
    {
        await using var rig = new Rig(script: static (server, _) => server.AnswersInitialize = false);
        rig.Client.Start();
        await rig.Transports.WaitForLaunchAsync(1);

        await rig.Client.ShutdownAsync();
        Assert.True(rig.Transports.Started[0].Transport.Killed);
        Assert.Equal(LanguageClientState.Stopped, rig.Client.State);
        Assert.False(await rig.Client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken));
    }

    static JsonObject Registration(string id, string method, JsonObject? options) =>
        new() { ["id"] = id, ["method"] = method, ["registerOptions"] = options };

    static Task Progress(FakeServer server, string kind, JsonObject value)
    {
        value["kind"] = kind;
        return server.NotifyAsync(LspMethods.Progress, new JsonObject { ["token"] = "t1", ["value"] = value });
    }
}

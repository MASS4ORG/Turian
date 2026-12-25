namespace Gaya.Ai;

/// <summary>An agent program speaking version 1 of the Agent Client Protocol.</summary>
/// <param name="id">Stable unique id.</param>
/// <param name="name">What the user sees.</param>
/// <param name="launch">The program's name and the arguments that make it speak the protocol.</param>
/// <param name="installUrl">The page that explains how to install it, or null.</param>
/// <param name="signIn">The arguments that sign the user in, or null when it has no such command.</param>
/// <param name="host">What it takes from the computer; the real one when null.</param>
/// <param name="icon">Its logo; the general one when null.</param>
public sealed class AcpProvider(string id, string name, ProcessLaunch launch, string? installUrl = null,
    IReadOnlyList<string>? signIn = null, AgentHost? host = null, string? icon = null) : IAgentProvider
{
    internal const int AuthRequired = -32000;

    readonly AgentHost host = host ?? AgentHost.Default;
    readonly Dictionary<string, AgentCatalog> catalogs = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Id => id;

    /// <inheritdoc />
    public string Name => name;

    /// <inheritdoc />
    public string Icon => icon ?? Icons.Chat;

    /// <inheritdoc />
    public AgentKind Kind => AgentKind.CommandLine;

    /// <inheritdoc />
    public IAgentHistory History => field ??= new AcpHistory(this);

    /// <inheritdoc />
    public async Task<AgentStatus> GetStatusAsync(CancellationToken cancellation = default)
    {
        if (Program() is not { } program)
        {
            return new(AgentAvailability.NotInstalled, Message: $"{Name} was not found.") { InstallUrl = installUrl };
        }

        var login = signIn is null ? null : new ProcessLaunch(program, signIn, null, null);
        try
        {
            await using var peer = Open(program, null);
            var hello = await HandshakeAsync(peer, cancellation).ConfigureAwait(false);
            return new(AgentAvailability.Ready, hello.Obj("agentInfo").Str("version"))
            {
                SignIn = login,
                InstallUrl = installUrl,
            };
        }
        catch (AgentException ex)
        {
            return new(ex.SignInNeeded ? AgentAvailability.SignedOut : AgentAvailability.Failed, Message: ex.Message)
            {
                SignIn = login,
                InstallUrl = installUrl,
            };
        }
    }

    /// <inheritdoc />
    public async Task<AgentCatalog> GetCatalogAsync(string workingDirectory, CancellationToken cancellation = default)
    {
        lock (catalogs)
        {
            if (catalogs.TryGetValue(workingDirectory, out var cached))
            {
                return cached;
            }
        }

        await using var peer = Open(Require(), workingDirectory);
        var hello = await HandshakeAsync(peer, cancellation).ConfigureAwait(false);
        var reply = await CallAsync(peer, "session/new",
            new JsonObject { ["cwd"] = workingDirectory, ["mcpServers"] = new JsonArray() }, cancellation)
            .ConfigureAwait(false);
        var config = new AcpConfig();
        config.Read(reply);
        var catalog = config.Catalog();

        // The session only existed to read the choices, so it is removed where the agent can.
        var sessions = hello.Obj("agentCapabilities").Obj("sessionCapabilities");
        foreach (var method in (string[])["close", "delete"])
        {
            if (sessions.At(method) is not null && reply.Str("sessionId") is { } probe)
            {
                try
                {
                    await CallAsync(peer, $"session/{method}", new JsonObject { ["sessionId"] = probe }, cancellation)
                        .ConfigureAwait(false);
                }
                catch (AgentException)
                {
                    // Leaving the empty session behind is harmless.
                }
            }
        }

        lock (catalogs)
        {
            catalogs[workingDirectory] = catalog;
        }

        return catalog;
    }

    /// <inheritdoc />
    public Task<AgentQuota?> GetQuotaAsync(CancellationToken cancellation = default) =>
        Task.FromResult<AgentQuota?>(null);

    /// <inheritdoc />
    public async Task<IAgentSession> StartAsync(string workingDirectory, string? sessionId, AgentChoices choices,
        CancellationToken cancellation = default)
    {
        var peer = new RpcPeer(host.Start(Launch(Require(), workingDirectory)), versioned: true);
        var session = new AcpSession(peer);
        try
        {
            var hello = await HandshakeAsync(peer, cancellation).ConfigureAwait(false);
            await session.StartAsync(hello.Obj("agentCapabilities") ?? [], workingDirectory, sessionId, choices,
                cancellation).ConfigureAwait(false);
            return session;
        }
        catch (RpcError ex)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw Explain(ex);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    ProcessLaunch Launch(string program, string? folder) =>
        launch with { FileName = program, WorkingDirectory = folder };

    RpcPeer Open(string program, string? folder) => new(host.Start(Launch(program, folder)), versioned: true);

    internal RpcPeer Open(string folder) => Open(Require(), folder);

    internal static async Task<JsonNode?> HandshakeAsync(RpcPeer peer, CancellationToken cancellation)
    {
        peer.Start();
        return await CallAsync(peer, "initialize", new JsonObject
        {
            ["protocolVersion"] = 1,
            ["clientCapabilities"] = new JsonObject
            {
                ["fs"] = new JsonObject { ["readTextFile"] = false, ["writeTextFile"] = false },
                ["terminal"] = false,
            },
            ["clientInfo"] = new JsonObject { ["name"] = "gaya", ["title"] = "Gaya", ["version"] = AgentHost.Version },
        }, cancellation).ConfigureAwait(false);
    }

    internal static async Task<JsonNode?> CallAsync(RpcPeer peer, string method, JsonObject parameters,
        CancellationToken cancellation)
    {
        try
        {
            return await peer.CallAsync(method, parameters, cancellation)
                .WaitAsync(TimeSpan.FromSeconds(60), cancellation).ConfigureAwait(false);
        }
        catch (RpcError ex)
        {
            throw Explain(ex);
        }
        catch (TimeoutException ex)
        {
            throw new AgentException("The agent did not answer.", ex);
        }
    }

    static AgentException Explain(RpcError error) =>
        new(error.Message, error) { SignInNeeded = error.Code == AuthRequired };

    string? Program() => host.Find(launch.FileName);

    string Require() => Program() ?? throw new AgentException($"{Name} was not found.");
}

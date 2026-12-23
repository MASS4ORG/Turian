namespace Gaya.Ai;

/// <summary>The Codex program installed on this computer, through its app server.</summary>
/// <param name="host">What it takes from the computer; the real one when null.</param>
public sealed class CodexProvider(AgentHost? host = null) : IAgentProvider
{
    static readonly TimeSpan ProbeLife = TimeSpan.FromSeconds(15);
    const string InstallUrl = "https://developers.openai.com/codex/cli";

    readonly AgentHost host = host ?? AgentHost.Default;
    readonly Lock gate = new();
    Task<Probe>? probe;
    DateTimeOffset probedAt;

    /// <inheritdoc />
    public string Id => "codex";

    /// <inheritdoc />
    public string Name => "Codex";

    /// <inheritdoc />
    public string Icon => Icons.AiCodex;

    /// <inheritdoc />
    public AgentKind Kind => AgentKind.CommandLine;

    /// <inheritdoc />
    public IAgentHistory History => field ??= new CodexHistory(folder => Open(Require(), folder));

    internal static IReadOnlyList<AgentMode> Modes { get; } =
    [
        new("read-only", "Read only", "Reads; asks before anything else."),
        new("ask", "Ask", "Works in the folder; asks for more."),
        new("full", "Full access", "Never asks and is not sandboxed."),
    ];

    /// <inheritdoc />
    public async Task<AgentStatus> GetStatusAsync(CancellationToken cancellation = default)
    {
        if (Program() is not { } program)
        {
            return new(AgentAvailability.NotInstalled, Message: "Codex was not found.") { InstallUrl = InstallUrl };
        }

        var signIn = new ProcessLaunch(program, ["login"], null, null);
        try
        {
            var found = await ProbeAsync(program, cancellation).ConfigureAwait(false);
            var account = found.Account.Obj("account");
            var signedOut = account is null && found.Account.Flag("requiresOpenaiAuth");
            return new(signedOut ? AgentAvailability.SignedOut : AgentAvailability.Ready, found.Version,
                account.Str("planType") is { Length: > 0 } plan ? $"ChatGPT {char.ToUpperInvariant(plan[0])}{plan[1..]}"
                    : null, signedOut ? "Sign in to Codex." : null)
            {
                SignIn = signIn,
                InstallUrl = InstallUrl,
            };
        }
        catch (AgentException ex)
        {
            return new(AgentAvailability.Failed, Message: ex.Message) { SignIn = signIn, InstallUrl = InstallUrl };
        }
    }

    /// <inheritdoc />
    public async Task<AgentCatalog> GetCatalogAsync(string workingDirectory, CancellationToken cancellation = default)
    {
        var found = await ProbeAsync(Require(), cancellation).ConfigureAwait(false);
        return new(found.Models, Modes, "ask");
    }

    /// <inheritdoc />
    public async Task<AgentQuota?> GetQuotaAsync(CancellationToken cancellation = default)
    {
        if (Program() is not { } program)
        {
            return null;
        }

        var found = await ProbeAsync(program, cancellation).ConfigureAwait(false);
        return Quota(found.Limits, host.Time.GetUtcNow());
    }

    /// <inheritdoc />
    public async Task<IAgentSession> StartAsync(string workingDirectory, string? sessionId, AgentChoices choices,
        CancellationToken cancellation = default)
    {
        var session = new CodexSession(Open(Require(), workingDirectory), workingDirectory, choices);
        try
        {
            await session.StartAsync(sessionId, cancellation).ConfigureAwait(false);
            return session;
        }
        catch (RpcError ex)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw new AgentException(ex.Message, ex)
            {
                SessionUnknown = sessionId is not null && (ex.Message.Contains("not found", StringComparison.Ordinal)
                    || ex.Message.Contains("no rollout", StringComparison.Ordinal)),
            };
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static AgentQuota? Quota(JsonObject? limits, DateTimeOffset now)
    {
        var windows = ((string[])["primary", "secondary"]).Select(key => Window(limits.Obj(key), key))
            .OfType<QuotaWindow>().ToList();
        return windows.Count > 0 ? new(windows, now) : null;
    }

    static QuotaWindow? Window(JsonObject? window, string key)
    {
        if (window.Number("usedPercent") is not { } used)
        {
            return null;
        }

        var minutes = window.Long("windowDurationMins");
        var name = minutes switch
        {
            10080 => "Week",
            300 => "5 hours",
            >= 1440 => $"{minutes / 1440} days",
            > 0 => $"{minutes / 60} hours",
            _ => key,
        };
        DateTimeOffset? resets = window.Long("resetsAt") is > 0 and var seconds
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
        return new(name, used, resets);
    }

    internal static IReadOnlyList<AgentModel> Models(JsonNode? list) =>
    [
        .. list.Items("data").Where(static m => m.Str("id") is not null && !m.Flag("hidden")).Select(static m =>
            new AgentModel(m.Text("id"), m.Str("displayName") ?? m.Text("id"), m.Str("description"))
            {
                Efforts = [.. m.Items("supportedReasoningEfforts").Select(static e => e.Text("reasoningEffort"))],
                DefaultEffort = m.Str("defaultReasoningEffort"),
                IsDefault = m.Flag("isDefault"),
            }),
    ];

    /// <summary>Starts an app server; the handshake is the first thing to await on it.</summary>
    RpcPeer Open(string program, string? folder) =>
        new(host.Start(new ProcessLaunch(program, ["app-server"], folder, null)), versioned: false);

    internal static async Task<JsonNode?> HandshakeAsync(RpcPeer peer, CancellationToken cancellation)
    {
        var reply = await peer.CallAsync("initialize", new JsonObject
        {
            ["clientInfo"] = new JsonObject { ["name"] = "gaya", ["title"] = "Gaya", ["version"] = AgentHost.Version },
        }, cancellation).ConfigureAwait(false);
        await peer.NotifyAsync("initialized", cancellation: cancellation).ConfigureAwait(false);
        return reply;
    }

    string? Program() => host.Find("codex");

    string Require() => Program() ?? throw new AgentException("Codex was not found.");

    Task<Probe> ProbeAsync(string program, CancellationToken cancellation)
    {
        lock (gate)
        {
            var stale = probe is null || probe.IsFaulted || probe.IsCanceled
                        || (probe.IsCompleted && host.Time.GetUtcNow() - probedAt > ProbeLife);
            if (stale)
            {
                probedAt = host.Time.GetUtcNow();
                probe = RunProbeAsync(program);
            }

            return probe!.WaitAsync(cancellation);
        }
    }

    async Task<Probe> RunProbeAsync(string program)
    {
        await Task.Yield();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var peer = Open(program, null);
        peer.Start();
        try
        {
            var hello = await HandshakeAsync(peer, limit.Token).ConfigureAwait(false);
            var models = await peer.CallAsync("model/list", [], limit.Token).ConfigureAwait(false);
            var account = await OptionalAsync(peer, "account/read", limit.Token).ConfigureAwait(false);
            var limits = await OptionalAsync(peer, "account/rateLimits/read", limit.Token).ConfigureAwait(false);
            probedAt = host.Time.GetUtcNow();

            // The server names itself as client/version followed by details of the system.
            var version = hello.Str("userAgent")?.Split(' ')[0].Split('/').Last();
            return new(Models(models), account as JsonObject ?? [], limits.Obj("rateLimits"), version);
        }
        catch (RpcError ex)
        {
            throw new AgentException(ex.Message, ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new AgentException("Codex did not answer.", ex);
        }
    }

    static async Task<JsonNode?> OptionalAsync(RpcPeer peer, string method, CancellationToken cancellation)
    {
        try
        {
            return await peer.CallAsync(method, [], cancellation).ConfigureAwait(false);
        }
        catch (RpcError)
        {
            return null;
        }
    }

    sealed record Probe(IReadOnlyList<AgentModel> Models, JsonObject Account, JsonObject? Limits, string? Version);
}

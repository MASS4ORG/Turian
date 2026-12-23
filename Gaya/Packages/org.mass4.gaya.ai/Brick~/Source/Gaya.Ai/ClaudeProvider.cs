namespace Gaya.Ai;

/// <summary>The Claude Code program installed on this computer.</summary>
/// <param name="host">What it takes from the computer; the real one when null.</param>
public sealed class ClaudeProvider(AgentHost? host = null) : IAgentProvider
{
    static readonly TimeSpan ProbeLife = TimeSpan.FromSeconds(15);
    readonly AgentHost host = host ?? AgentHost.Default;
    readonly Lock gate = new();
    Task<Probe>? probe;
    DateTimeOffset probedAt;

    /// <inheritdoc />
    public string Id => "claude";

    /// <inheritdoc />
    public string Name => "Claude Code";

    /// <inheritdoc />
    public string Icon => Icons.AiClaude;

    /// <inheritdoc />
    public AgentKind Kind => AgentKind.CommandLine;

    /// <inheritdoc />
    public IAgentHistory History => field ??= new ClaudeHistory(host);

    const string InstallUrl = "https://code.claude.com/docs";

    internal static IReadOnlyList<AgentMode> Modes { get; } =
    [
        new("default", "Ask", "Asks before it edits files or runs commands."),
        new("acceptEdits", "Accept edits", "Edits files in the folder; asks before commands."),
        new("plan", "Plan", "Reads and makes a plan; changes nothing."),
        new("auto", "Auto", "Decides itself what is safe and asks about the rest."),
        new("bypassPermissions", "Full access", "Never asks."),
    ];

    /// <inheritdoc />
    public async Task<AgentStatus> GetStatusAsync(CancellationToken cancellation = default)
    {
        if (Program() is not { } program)
        {
            return new(AgentAvailability.NotInstalled, Message: "Claude Code was not found.")
            {
                InstallUrl = InstallUrl,
            };
        }

        var signIn = new ProcessLaunch(program, ["auth", "login"], null, null);
        try
        {
            var found = await ProbeAsync(program, cancellation).ConfigureAwait(false);
            var account = found.Initialize.Obj("account");
            return account is { Count: > 0 }
                ? new(AgentAvailability.Ready, found.Initialize.Str("claude_code_version"),
                    account.Str("subscriptionType"))
                { SignIn = signIn, InstallUrl = InstallUrl }
                : new(AgentAvailability.SignedOut, found.Initialize.Str("claude_code_version"),
                    Message: "Sign in to Claude Code.")
                { SignIn = signIn, InstallUrl = InstallUrl };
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
        return new(Models(found.Initialize), Modes, "default");
    }

    /// <inheritdoc />
    public async Task<AgentQuota?> GetQuotaAsync(CancellationToken cancellation = default)
    {
        if (Program() is not { } program)
        {
            return null;
        }

        var found = await ProbeAsync(program, cancellation).ConfigureAwait(false);
        return Quota(found.Usage, host.Time.GetUtcNow());
    }

    /// <inheritdoc />
    public async Task<IAgentSession> StartAsync(string workingDirectory, string? sessionId, AgentChoices choices,
        CancellationToken cancellation = default)
    {
        var session = new ClaudeSession(host, Require(), workingDirectory, sessionId, choices);
        try
        {
            await session.StartAsync(cancellation).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static IReadOnlyList<AgentModel> Models(JsonObject initialize) =>
    [
        .. initialize.Items("models").Where(static model => model.Str("value") is not null).Select(static model =>
            new AgentModel(model.Text("value"), model.Str("displayName") ?? model.Text("value"),
                model.Str("description"))
            {
                Efforts = model.Flag("supportsEffort")
                    ? [.. model.Items("supportedEffortLevels").Select(static level => level.ToString())]
                    : [],
                IsDefault = model.Str("value") == "default",
            }),
    ];

    internal static AgentQuota? Quota(JsonObject usage, DateTimeOffset now)
    {
        var limits = usage.Obj("rate_limits");
        var windows = new List<QuotaWindow>();
        foreach (var key in (string[])["five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet"])
        {
            if (limits.Obj(key) is { } window && window.Number("utilization") is { } used)
            {
                DateTimeOffset? resets = DateTimeOffset.TryParse(window.Str("resets_at"),
                    System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : null;
                windows.Add(new(WindowName(key), used, resets));
            }
        }

        return windows.Count > 0 ? new(windows, now) : null;
    }

    internal static string WindowName(string key) => key switch
    {
        "five_hour" => "5 hours",
        "seven_day" => "Week",
        "seven_day_opus" => "Week (Opus)",
        "seven_day_sonnet" => "Week (Sonnet)",
        _ => key.Replace('_', ' '),
    };

    string? Program() => host.Find("claude");

    string Require() => Program() ?? throw new AgentException("Claude Code was not found.");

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
        // Safe mode: asking for the status must not run the user's hooks or MCP servers.
        var lines = host.Start(new ProcessLaunch(program,
            [.. ClaudeSession.StreamArguments, "--no-session-persistence", "--safe-mode"], null, null));
        await using var connection = new ClaudeConnection(lines);
        connection.Start();
        var initialize = await connection.RequestAsync(ClaudeSession.Initialize()).ConfigureAwait(false);
        JsonObject usage = [];
        try
        {
            usage = await connection.RequestAsync(new JsonObject { ["subtype"] = "get_usage" }).ConfigureAwait(false);
        }
        catch (AgentException)
        {
            // An older version or an API key has no usage to report.
        }

        probedAt = host.Time.GetUtcNow();
        return new(initialize, usage);
    }

    sealed record Probe(JsonObject Initialize, JsonObject Usage);
}

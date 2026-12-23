namespace Gaya.Ai;

/// <summary>The agents the studio knows.</summary>
public static class AgentProviders
{
    /// <summary>The built-in agents and the ones the user added.</summary>
    /// <param name="settings">How the agents are set up and which ones the user added.</param>
    /// <param name="host">What they take from the computer; the real one when null.</param>
    /// <returns>The agents, built-in ones first.</returns>
    public static IReadOnlyList<IAgentProvider> Create(AiSettings settings, AgentHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AgentHost For(string id) => settings.OptionsFor(id).Apply(id, host ?? AgentHost.Default);

        AcpProvider Acp(string id, string name, string program, string[] arguments, string url, string[]? signIn,
            string icon) =>
            new(id, name, new ProcessLaunch(program, arguments, null, null), url, signIn, For(id), icon);

        List<IAgentProvider> providers =
        [
            new ClaudeProvider(For("claude")),
            new CodexProvider(For("codex")),
            Acp("opencode", "OpenCode", "opencode", ["acp"], "https://opencode.ai/docs", ["auth", "login"],
                Icons.AiOpenCode),
            Acp("gemini", "Gemini CLI", "gemini", ["--acp"], "https://geminicli.com/docs", null, Icons.AiGemini),
            Acp("copilot", "GitHub Copilot", "copilot", ["--acp", "--stdio"],
                "https://docs.github.com/copilot/concepts/agents/about-copilot-cli", null, Icons.AiCopilot),
        ];
        foreach (var agent in settings.CustomAgents)
        {
            var parts = ProgramLocator.Split(agent.Command);
            if (parts.Count > 0 && providers.All(p => p.Id != agent.Id))
            {
                providers.Add(new AcpProvider(agent.Id, agent.Name,
                    new ProcessLaunch(parts[0], [.. parts.Skip(1)], null, null), host: For(agent.Id)));
            }
        }

        return providers;
    }

    /// <summary>The variable that moves an agent's configuration folder, or null when it has none.</summary>
    /// <param name="providerId">The agent.</param>
    public static string? HomeVariable(string providerId) => providerId switch
    {
        "claude" => "CLAUDE_CONFIG_DIR",
        "codex" => "CODEX_HOME",
        _ => null,
    };
}

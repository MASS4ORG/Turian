namespace Gaya.Ai;

/// <summary>How the studio reaches an agent.</summary>
public enum AgentKind
{
    /// <summary>A program installed on this computer, which brings its own sign-in, tools and settings.</summary>
    CommandLine,

    /// <summary>A model API the studio calls itself, with a key and tools of its own.</summary>
    Api,
}

/// <summary>Whether an agent can be used now.</summary>
public enum AgentAvailability
{
    /// <summary>Installed and signed in, as far as it can tell without a request.</summary>
    Ready,

    /// <summary>The program was not found, or the API has no address or key.</summary>
    NotInstalled,

    /// <summary>Installed, but the user has to sign in first.</summary>
    SignedOut,

    /// <summary>It was found but did not answer as expected.</summary>
    Failed,
}

/// <summary>What is known about an agent before a conversation starts.</summary>
/// <param name="Availability">Whether it can be used now.</param>
/// <param name="Version">The program's version, or null when unknown.</param>
/// <param name="Plan">The subscription or account kind, such as <c>Claude Pro</c>, or null when unknown.</param>
/// <param name="Message">What to tell the user when it is not ready, or null.</param>
public sealed record AgentStatus(
    AgentAvailability Availability,
    string? Version = null,
    string? Plan = null,
    string? Message = null)
{
    /// <summary>The command that signs the user in, to run in a terminal; null when there is none.</summary>
    public ProcessLaunch? SignIn { get; init; }

    /// <summary>The command that signs the user out, or null when there is none.</summary>
    public ProcessLaunch? SignOut => SignIn is { Arguments: [.., "login"] } launch
        ? launch with { Arguments = [.. launch.Arguments.SkipLast(1), "logout"] }
        : null;

    /// <summary>The page that explains how to install the agent, or null.</summary>
    public string? InstallUrl { get; init; }
}

/// <summary>A model an agent offers.</summary>
/// <param name="Id">The id the agent knows it by.</param>
/// <param name="Name">What the user sees.</param>
/// <param name="Description">One sentence about it, or null.</param>
public sealed record AgentModel(string Id, string Name, string? Description = null)
{
    /// <summary>The reasoning efforts the model supports, lowest first; empty when it has no such choice.</summary>
    public IReadOnlyList<string> Efforts { get; init; } = [];

    /// <summary>The effort used when none is chosen, or null when the agent decides.</summary>
    public string? DefaultEffort { get; init; }

    /// <summary>Whether the agent uses this model when none is chosen.</summary>
    public bool IsDefault { get; init; }
}

/// <summary>A way of working an agent offers, such as planning only or editing without asking.</summary>
/// <param name="Id">The id the agent knows it by.</param>
/// <param name="Name">What the user sees.</param>
/// <param name="Description">One sentence about it, or null.</param>
public sealed record AgentMode(string Id, string Name, string? Description = null);

/// <summary>The choices an agent offers for a conversation.</summary>
/// <param name="Models">The models, in the agent's order.</param>
/// <param name="Modes">The modes, in the agent's order; empty when it has none.</param>
/// <param name="DefaultMode">The id of the mode used when none is chosen, or null.</param>
public sealed record AgentCatalog(
    IReadOnlyList<AgentModel> Models,
    IReadOnlyList<AgentMode> Modes,
    string? DefaultMode = null)
{
    /// <summary>A catalog without any choice.</summary>
    public static AgentCatalog Empty { get; } = new([], []);
}

/// <summary>One limit of a plan, such as the five-hour window.</summary>
/// <param name="Name">What the user sees, such as <c>5 hours</c> or <c>Week</c>.</param>
/// <param name="UsedPercent">How much is used, from 0 to 100.</param>
/// <param name="ResetsAt">When it starts again, or null when unknown.</param>
public sealed record QuotaWindow(string Name, double UsedPercent, DateTimeOffset? ResetsAt);

/// <summary>How much of a plan is used.</summary>
/// <param name="Windows">The limits, shortest first.</param>
/// <param name="ReadAt">When the agent reported them.</param>
public sealed record AgentQuota(IReadOnlyList<QuotaWindow> Windows, DateTimeOffset ReadAt);

/// <summary>The settings of a conversation; a null choice leaves it to the agent.</summary>
/// <param name="Model">The model's id.</param>
/// <param name="Effort">The reasoning effort, one of <see cref="AgentModel.Efforts"/>.</param>
/// <param name="Mode">The mode's id.</param>
public sealed record AgentChoices(string? Model = null, string? Effort = null, string? Mode = null);

/// <summary>A message to an agent.</summary>
/// <param name="Text">What the user wrote.</param>
/// <param name="Files">Absolute paths of the files the user attached.</param>
public sealed record AgentPrompt(string Text, IReadOnlyList<string> Files);

/// <summary>An agent the studio can talk to. Safe to call from any thread.</summary>
public interface IAgentProvider
{
    /// <summary>Stable unique id, such as <c>claude</c>; conversations and favorites are stored under it.</summary>
    string Id { get; }

    /// <summary>What the user sees.</summary>
    string Name { get; }

    /// <summary>The id of its logo in the icon theme.</summary>
    string Icon => Icons.Chat;

    /// <summary>How the studio reaches it.</summary>
    AgentKind Kind { get; }

    /// <summary>The conversations the agent keeps itself, or null when only the studio has them.</summary>
    IAgentHistory? History => null;

    /// <summary>Looks whether the agent can be used; never throws for an agent that is missing or broken.</summary>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>What is known about it.</returns>
    Task<AgentStatus> GetStatusAsync(CancellationToken cancellation = default);

    /// <summary>Reads the models and modes the agent offers. Sends nothing to a model.</summary>
    /// <param name="workingDirectory">The folder a conversation would work in.</param>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>The choices.</returns>
    Task<AgentCatalog> GetCatalogAsync(string workingDirectory, CancellationToken cancellation = default);

    /// <summary>Reads how much of the user's plan is used. Sends nothing to a model.</summary>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>The limits, or null when the agent does not report any.</returns>
    Task<AgentQuota?> GetQuotaAsync(CancellationToken cancellation = default);

    /// <summary>Starts a conversation, or continues a stored one.</summary>
    /// <param name="workingDirectory">The folder the agent works in.</param>
    /// <param name="sessionId">The id an earlier session reported, or null for a new conversation.</param>
    /// <param name="choices">The model, effort and mode to start with.</param>
    /// <param name="cancellation">Cancels the start.</param>
    /// <returns>The running session.</returns>
    /// <exception cref="AgentException">The agent did not start or refused the conversation.</exception>
    Task<IAgentSession> StartAsync(string workingDirectory, string? sessionId, AgentChoices choices,
        CancellationToken cancellation = default);
}

/// <summary>A running conversation with an agent. One prompt runs at a time.</summary>
public interface IAgentSession : IAsyncDisposable
{
    /// <summary>
    /// What the agent does, in order. Read by one consumer for the life of the session; it completes when the agent
    /// ends.
    /// </summary>
    IAsyncEnumerable<AgentEvent> Events { get; }

    /// <summary>Sends a message; the answer arrives in <see cref="Events"/> up to <see cref="TurnEnded"/>.</summary>
    /// <param name="prompt">The message.</param>
    /// <param name="cancellation">Cancels sending, not the answer.</param>
    /// <returns>A task that completes once the agent has the message.</returns>
    Task SendAsync(AgentPrompt prompt, CancellationToken cancellation = default);

    /// <summary>Stops the current answer; <see cref="TurnEnded"/> still follows.</summary>
    /// <param name="cancellation">Cancels the request.</param>
    /// <returns>A task that completes once the agent was told.</returns>
    Task InterruptAsync(CancellationToken cancellation = default);

    /// <summary>Changes the model, effort or mode for the messages that follow.</summary>
    /// <param name="choices">The new choices; a null one stays as it is.</param>
    /// <param name="cancellation">Cancels the request.</param>
    /// <returns>A task that completes once the agent accepted them.</returns>
    /// <exception cref="AgentException">The agent refused a choice.</exception>
    Task ConfigureAsync(AgentChoices choices, CancellationToken cancellation = default);
}

/// <summary>An agent that did not start, refused a request or stopped answering, in words for the user.</summary>
/// <param name="message">What went wrong.</param>
/// <param name="inner">The cause, or null.</param>
public sealed class AgentException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Whether the agent no longer knows the conversation that was to be continued.</summary>
    public bool SessionUnknown { get; init; }

    /// <summary>Whether the user has to sign in first.</summary>
    public bool SignInNeeded { get; init; }
}

namespace Gaya.Ai;

/// <summary>Something an agent did or reported during a conversation.</summary>
public abstract record AgentEvent;

/// <summary>The agent named the conversation, so it can be continued later.</summary>
/// <param name="SessionId">The id for <see cref="IAgentProvider.StartAsync"/>.</param>
public sealed record SessionStarted(string SessionId) : AgentEvent;

/// <summary>More text of an answer.</summary>
/// <param name="MessageId">Groups the pieces of one message; a new id starts a new message.</param>
/// <param name="Text">The piece, to append.</param>
public sealed record TextAdded(string MessageId, string Text) : AgentEvent;

/// <summary>More text of the agent's reasoning.</summary>
/// <param name="MessageId">Groups the pieces of one thought.</param>
/// <param name="Text">The piece, to append.</param>
public sealed record ThoughtAdded(string MessageId, string Text) : AgentEvent;

/// <summary>What a tool does, which decides its icon.</summary>
public enum ToolKind
{
    /// <summary>Reads files.</summary>
    Read,

    /// <summary>Changes, creates, moves or deletes files.</summary>
    Edit,

    /// <summary>Searches files or their text.</summary>
    Search,

    /// <summary>Runs a command.</summary>
    Execute,

    /// <summary>Reads from the web.</summary>
    Fetch,

    /// <summary>Hands work to another agent.</summary>
    Delegate,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>How far a tool call is.</summary>
public enum ToolStatus
{
    /// <summary>Announced, running or waiting for the user.</summary>
    Running,

    /// <summary>Finished.</summary>
    Completed,

    /// <summary>Failed, refused or interrupted.</summary>
    Failed,
}

/// <summary>A change a tool makes to a file.</summary>
/// <param name="Path">The absolute path.</param>
/// <param name="OldText">The replaced text, or null for a new file.</param>
/// <param name="NewText">The new text.</param>
public sealed record FileEdit(string Path, string? OldText, string NewText);

/// <summary>A tool the agent uses.</summary>
/// <param name="Id">The call's id, unique in the conversation.</param>
/// <param name="Title">What it does, such as the command it runs or the file it reads.</param>
/// <param name="Kind">What kind of tool it is.</param>
/// <param name="Status">How far it is.</param>
public sealed record ToolCall(string Id, string Title, ToolKind Kind, ToolStatus Status)
{
    /// <summary>What the tool printed or returned so far; may hold terminal color escapes.</summary>
    public string Output { get; init; } = string.Empty;

    /// <summary>The changes it makes.</summary>
    public IReadOnlyList<FileEdit> Edits { get; init; } = [];

    /// <summary>The absolute paths of the files it works on.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
}

/// <summary>A tool call started or changed; it replaces the earlier state with the same id.</summary>
/// <param name="Call">The whole state.</param>
public sealed record ToolChanged(ToolCall Call) : AgentEvent;

/// <summary>How far a step of a plan is.</summary>
public enum PlanStatus
{
    /// <summary>Not started.</summary>
    Pending,

    /// <summary>The agent works on it.</summary>
    Active,

    /// <summary>Done.</summary>
    Done,
}

/// <summary>A step of the agent's plan.</summary>
/// <param name="Text">What to do.</param>
/// <param name="Status">How far it is.</param>
public sealed record PlanStep(string Text, PlanStatus Status);

/// <summary>The agent made or changed its plan.</summary>
/// <param name="Steps">The whole plan.</param>
public sealed record PlanChanged(IReadOnlyList<PlanStep> Steps) : AgentEvent;

/// <summary>What an answer to a request does.</summary>
public enum ApprovalAnswer
{
    /// <summary>Allows it this time.</summary>
    Allow,

    /// <summary>Allows it from now on, as the option's name says.</summary>
    AllowAlways,

    /// <summary>Refuses it.</summary>
    Deny,
}

/// <summary>An answer the user can give.</summary>
/// <param name="Id">The id to answer with.</param>
/// <param name="Name">What the user sees.</param>
/// <param name="Answer">What it does.</param>
public sealed record ApprovalOption(string Id, string Name, ApprovalAnswer Answer);

/// <summary>The agent waits until the user allows or refuses something.</summary>
/// <param name="Id">The request's id, unique in the conversation.</param>
/// <param name="ToolCallId">The tool call that needs it, or null.</param>
/// <param name="Title">What the agent wants to do.</param>
/// <param name="Detail">The command, the path or a reason; empty when the title says it all.</param>
/// <param name="Options">The possible answers.</param>
/// <param name="Answer">Answers with an option's id, or with null to refuse. Only the first call counts.</param>
public sealed record ApprovalRequested(
    string Id,
    string? ToolCallId,
    string Title,
    string Detail,
    IReadOnlyList<ApprovalOption> Options,
    Func<string?, Task> Answer) : AgentEvent;

/// <summary>A request that needs no answer any more, because it was answered or the turn stopped.</summary>
/// <param name="Id">The request's id.</param>
public sealed record ApprovalClosed(string Id) : AgentEvent;

/// <summary>Tokens and money an answer used.</summary>
/// <param name="Input">Input tokens that were not read from a cache.</param>
/// <param name="CachedInput">Input tokens read from a cache.</param>
/// <param name="Output">Output tokens, reasoning included.</param>
/// <param name="CostUsd">
/// What the agent says it costs in US dollars, or null when it does not say. On a subscription it is the price the same
/// work would have through the API.
/// </param>
public sealed record TokenUsage(long Input, long CachedInput, long Output, decimal? CostUsd = null)
{
    /// <summary>Nothing used.</summary>
    public static TokenUsage None { get; } = new(0, 0, 0);

    /// <summary>All tokens.</summary>
    public long Total => Input + CachedInput + Output;

    /// <summary>Adds two usages; the cost is null only when neither has one.</summary>
    /// <param name="left">One usage.</param>
    /// <param name="right">The other usage.</param>
    /// <returns>The sum.</returns>
    public static TokenUsage operator +(TokenUsage left, TokenUsage right) => new(left.Input + right.Input,
        left.CachedInput + right.CachedInput, left.Output + right.Output,
        left.CostUsd is null && right.CostUsd is null ? null : (left.CostUsd ?? 0m) + (right.CostUsd ?? 0m));
}

/// <summary>Usage since the last report, to add to the conversation's total.</summary>
/// <param name="Model">The model that used it, or null when unknown.</param>
/// <param name="Usage">The tokens and the cost.</param>
public sealed record UsageAdded(string? Model, TokenUsage Usage) : AgentEvent;

/// <summary>How full the model's context is.</summary>
/// <param name="Used">Tokens in the context.</param>
/// <param name="Size">Tokens that fit.</param>
public sealed record ContextChanged(long Used, long Size) : AgentEvent;

/// <summary>The agent reported how much of the plan is used.</summary>
/// <param name="Quota">The limits it named; other limits stay as they were.</param>
public sealed record QuotaChanged(AgentQuota Quota) : AgentEvent;

/// <summary>The agent proposed a title for the conversation.</summary>
/// <param name="Title">The title.</param>
public sealed record TitleChanged(string Title) : AgentEvent;

/// <summary>The model, effort or mode changed; a null choice is unchanged.</summary>
/// <param name="Choices">The choices in force.</param>
public sealed record ChoicesChanged(AgentChoices Choices) : AgentEvent;

/// <summary>A message from the agent program itself, such as a retry or a compacted context.</summary>
/// <param name="Text">The message.</param>
/// <param name="IsError">Whether something went wrong.</param>
public sealed record NoticeAdded(string Text, bool IsError = false) : AgentEvent;

/// <summary>How an answer ended.</summary>
public enum TurnOutcome
{
    /// <summary>The agent finished.</summary>
    Completed,

    /// <summary>The user stopped it.</summary>
    Interrupted,

    /// <summary>It failed.</summary>
    Failed,
}

/// <summary>The answer ended and the agent waits for the next message.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Error">What went wrong, or null.</param>
public sealed record TurnEnded(TurnOutcome Outcome, string? Error = null) : AgentEvent;

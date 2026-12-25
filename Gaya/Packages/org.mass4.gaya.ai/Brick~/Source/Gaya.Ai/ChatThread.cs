namespace Gaya.Ai;

/// <summary>What a conversation is doing now.</summary>
public enum ChatState
{
    /// <summary>Waiting for the user's next message.</summary>
    Idle,

    /// <summary>The agent answers.</summary>
    Working,

    /// <summary>The agent waits for the user to allow or refuse something.</summary>
    NeedsApproval,

    /// <summary>The last answer failed.</summary>
    Failed,
}

/// <summary>A conversation with an agent; only <see cref="ChatService"/> changes it, on the UI thread.</summary>
public sealed class ChatThread
{
    internal readonly List<ChatEntry> EntryList = [];
    internal readonly List<ApprovalRequested> ApprovalList = [];
    internal readonly List<AgentPrompt> QueueList = [];

    internal ChatThread(Guid id, string providerId, string workingDirectory)
    {
        Id = id;
        ProviderId = providerId;
        WorkingDirectory = workingDirectory;
    }

    /// <summary>The conversation's stable id.</summary>
    public Guid Id { get; }

    /// <summary>The agent it talks to.</summary>
    public string ProviderId { get; }

    /// <summary>The folder the agent works in.</summary>
    public string WorkingDirectory { get; }

    /// <summary>What the list shows; empty until the first message.</summary>
    public string Title { get; internal set; } = string.Empty;

    /// <summary>When it was created.</summary>
    public DateTimeOffset Created { get; internal set; }

    /// <summary>When something last happened in it.</summary>
    public DateTimeOffset Updated { get; internal set; }

    /// <summary>Whether the user put it away.</summary>
    public bool Settled { get; internal set; }

    /// <summary>The agent's id for continuing it, or null before it started.</summary>
    public string? SessionId { get; internal set; }

    /// <summary>The model, effort and mode in force.</summary>
    public AgentChoices Choices { get; internal set; } = new();

    /// <summary>Everything it used.</summary>
    public TokenUsage Usage { get; internal set; } = TokenUsage.None;

    /// <summary>Tokens in the model's context, or 0 when unknown.</summary>
    public long ContextUsed { get; internal set; }

    /// <summary>Tokens that fit in the context, or 0 when unknown.</summary>
    public long ContextSize { get; internal set; }

    /// <summary>The history; filled once <see cref="IsLoaded"/>.</summary>
    public IReadOnlyList<ChatEntry> Entries => EntryList;

    /// <summary>Whether the history was read from disk.</summary>
    public bool IsLoaded { get; internal set; }

    /// <summary>Whether its file could not be read; it is then shown as it is and never written.</summary>
    public bool Unreadable { get; internal set; }

    /// <summary>What it is doing.</summary>
    public ChatState State { get; internal set; }

    /// <summary>Whether something happened since the user last looked.</summary>
    public bool Unread { get; internal set; }

    /// <summary>The open requests to allow or refuse something.</summary>
    public IReadOnlyList<ApprovalRequested> Approvals => ApprovalList;

    /// <summary>Messages that are sent once the current answer ends.</summary>
    public IReadOnlyList<AgentPrompt> Queued => QueueList;

    /// <summary>Whether its history is still being read from the agent.</summary>
    public bool Reading { get; internal set; }

    /// <summary>Whether it was held in another program; it is the studio's too once the user goes on with it.</summary>
    public bool FromAgent { get; internal init; }

    /// <summary>Whether the agent's history of it was taken over.</summary>
    internal bool HistoryRead { get; set; }

    /// <summary>Whether the agent knows a newer state, such as after a turn in a terminal.</summary>
    internal bool ContinuedElsewhere { get; set; }

    internal bool TitleLocked { get; set; }
}

namespace Gaya.Ai;

/// <summary>A conversation an agent keeps itself, whichever program it was held in.</summary>
/// <param name="SessionId">The id for <see cref="IAgentProvider.StartAsync"/>.</param>
/// <param name="Title">What the agent calls it, or how it began.</param>
/// <param name="Updated">When something last happened in it.</param>
public sealed record StoredChat(string SessionId, string Title, DateTimeOffset Updated);

/// <summary>The conversations an agent keeps itself. Safe to call from any thread; sends nothing to a model.</summary>
public interface IAgentHistory
{
    /// <summary>Lists the conversations held in a folder.</summary>
    /// <param name="folder">The folder the agent worked in.</param>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>The conversations; empty when the agent keeps none.</returns>
    /// <exception cref="AgentException">The agent did not answer.</exception>
    Task<IReadOnlyList<StoredChat>> ListAsync(string folder, CancellationToken cancellation = default);

    /// <summary>Reads what was said and done in a conversation.</summary>
    /// <param name="folder">The folder the agent worked in.</param>
    /// <param name="sessionId">The conversation.</param>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>The entries, oldest first.</returns>
    /// <exception cref="AgentException">The conversation cannot be read.</exception>
    Task<IReadOnlyList<ChatEntry>> ReadAsync(string folder, string sessionId,
        CancellationToken cancellation = default);

    /// <summary>Removes a conversation for good; one that is already gone is no error.</summary>
    /// <param name="folder">The folder the agent worked in.</param>
    /// <param name="sessionId">The conversation.</param>
    /// <param name="cancellation">Cancels the request.</param>
    /// <returns>A task that completes once it is gone.</returns>
    /// <exception cref="AgentException">The agent keeps it.</exception>
    Task DeleteAsync(string folder, string sessionId, CancellationToken cancellation = default);
}

/// <summary>Collects the entries of a conversation while an agent's history is read.</summary>
sealed class HistoryReader
{
    readonly List<ChatEntry> entries = [];

    public void User(string text, DateTimeOffset at)
    {
        if (text.Trim() is { Length: > 0 } message)
        {
            entries.Add(new UserEntry(message, [], at));
        }
    }

    public void Add(AgentEvent agentEvent)
    {
        if (agentEvent is TurnEnded { Outcome: TurnOutcome.Failed, Error: { } error })
        {
            entries.Add(new NoticeEntry(error, true));
        }
        else
        {
            ChatService.Transcribe(entries, agentEvent);
        }
    }

    /// <summary>The entries; a tool without a result did not finish.</summary>
    public IReadOnlyList<ChatEntry> Finish()
    {
        foreach (var tool in entries.OfType<ToolEntry>().Where(static t => t.Call.Status == ToolStatus.Running))
        {
            tool.Call = tool.Call with { Status = ToolStatus.Failed };
        }

        return entries;
    }

    public static string TitleOf(string text)
    {
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length <= ChatService.TitleLength ? line : line[..ChatService.TitleLength] + "…";
    }
}

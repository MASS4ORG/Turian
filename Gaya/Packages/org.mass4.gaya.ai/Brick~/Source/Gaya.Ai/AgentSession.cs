namespace Gaya.Ai;

/// <summary>The part every agent's session shares: the event stream and the open approval requests.</summary>
abstract class AgentSession : IAgentSession
{
    readonly Channel<AgentEvent> events = Channel.CreateUnbounded<AgentEvent>();
    readonly Dictionary<string, Action> approvals = [];

    public IAsyncEnumerable<AgentEvent> Events => events.Reader.ReadAllAsync();

    public abstract Task SendAsync(AgentPrompt prompt, CancellationToken cancellation = default);

    public abstract Task InterruptAsync(CancellationToken cancellation = default);

    public abstract Task ConfigureAsync(AgentChoices choices, CancellationToken cancellation = default);

    public abstract ValueTask DisposeAsync();

    protected void Emit(AgentEvent agentEvent) => events.Writer.TryWrite(agentEvent);

    protected void Complete() => events.Writer.TryComplete();

    /// <summary>Asks the user; <paramref name="answer"/> gets the option's id, or null to refuse, once.</summary>
    protected void Ask(string id, string? toolCallId, string title, string detail,
        IReadOnlyList<ApprovalOption> options, Func<string?, Task> answer, Action? closed = null)
    {
        var done = 0;
        lock (approvals)
        {
            approvals[id] = () =>
            {
                if (Interlocked.Exchange(ref done, 1) == 0)
                {
                    closed?.Invoke();
                }
            };
        }

        Emit(new ApprovalRequested(id, toolCallId, title, detail, options, async option =>
        {
            if (Interlocked.Exchange(ref done, 1) != 0)
            {
                return;
            }

            Forget(id);
            Emit(new ApprovalClosed(id));
            try
            {
                await answer(option).ConfigureAwait(false);
            }
            catch (AgentException ex)
            {
                Emit(new NoticeAdded(ex.Message, true));
            }
        }));
    }

    /// <summary>Drops requests that need no answer any more; all when <paramref name="matches"/> is null.</summary>
    protected void CloseApprovals(Func<string, bool>? matches = null)
    {
        List<(string Id, Action Close)> closing;
        lock (approvals)
        {
            closing = [.. approvals.Where(pair => matches?.Invoke(pair.Key) ?? true).Select(p => (p.Key, p.Value))];
            foreach (var (id, _) in closing)
            {
                approvals.Remove(id);
            }
        }

        foreach (var (id, close) in closing)
        {
            close();
            Emit(new ApprovalClosed(id));
        }
    }

    void Forget(string id)
    {
        lock (approvals)
        {
            approvals.Remove(id);
        }
    }
}

/// <summary>Size limits of what a conversation keeps.</summary>
static class ChatLimits
{
    public const int ToolOutput = 64 * 1024;

    public static string Clip(string text) => text.Length <= ToolOutput ? text : text[^ToolOutput..];
}

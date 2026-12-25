namespace Gaya.Ai;

public sealed partial class ChatService
{
    static readonly TimeSpan IdleLife = TimeSpan.FromMinutes(10);
    internal const int TitleLength = 60;

    readonly Dictionary<ChatThread, ThreadRun> runs = [];
    readonly List<Task> closing = [];

    /// <summary>Sends a message, or queues it while the agent still answers.</summary>
    /// <param name="thread">The conversation.</param>
    /// <param name="prompt">The message.</param>
    public void Send(ChatThread thread, AgentPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(prompt);
        Load(thread);
        if (thread.Unreadable)
        {
            return;
        }

        Keep(thread);
        thread.Settled = false;
        thread.QueueList.Add(prompt);
        SendNext(thread);
    }

    /// <summary>Removes a queued message.</summary>
    /// <param name="thread">The conversation.</param>
    /// <param name="index">The position in <see cref="ChatThread.Queued"/>.</param>
    public void Unqueue(ChatThread thread, int index)
    {
        ArgumentNullException.ThrowIfNull(thread);
        if (index >= 0 && index < thread.QueueList.Count)
        {
            thread.QueueList.RemoveAt(index);
        }
    }

    /// <summary>Stops the current answer.</summary>
    /// <param name="thread">The conversation.</param>
    public void Interrupt(ChatThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        if (!runs.TryGetValue(thread, out var run) || !run.TurnActive)
        {
            return;
        }

        if (run.Session is not { } session)
        {
            // Still starting: nothing to tell yet, so the start is given up.
            Stop(thread);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await session.InterruptAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AgentException or ObjectDisposedException)
            {
                Post(() => Notice(thread, ex.Message, true));
            }
        });
    }

    /// <summary>Answers an open request.</summary>
    /// <param name="thread">The conversation.</param>
    /// <param name="approval">The request.</param>
    /// <param name="optionId">The chosen option, or null to refuse.</param>
    public void Answer(ChatThread thread, ApprovalRequested approval, string? optionId)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(approval);
        if (thread.ApprovalList.Remove(approval))
        {
            Resume(thread);
            _ = Task.Run(() => approval.Answer(optionId));
        }
    }

    /// <summary>Changes the model, effort or mode for the messages that follow.</summary>
    /// <param name="thread">The conversation.</param>
    /// <param name="choices">The new choices; a null one stays.</param>
    public void Configure(ChatThread thread, AgentChoices choices)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(choices);
        Load(thread);
        var old = thread.Choices;
        thread.Choices = new(choices.Model ?? old.Model, choices.Effort ?? old.Effort, choices.Mode ?? old.Mode);
        settings.Choices[thread.ProviderId] = thread.Choices;
        SettingsEdited?.Invoke();
        if (thread.EntryList.Count > 0)
        {
            Touch(thread);
        }

        if (runs.TryGetValue(thread, out var run))
        {
            run.Then(async () =>
            {
                if (run.Session is not { } session)
                {
                    return;
                }

                try
                {
                    await session.ConfigureAsync(choices).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is AgentException or ObjectDisposedException)
                {
                    Post(() =>
                    {
                        thread.Choices = old;
                        Notice(thread, ex.Message, true);
                    });
                }
            });
        }
    }

    void SendNext(ChatThread thread)
    {
        if (stopping || thread.State is ChatState.Working or ChatState.NeedsApproval || thread.QueueList.Count == 0)
        {
            return;
        }

        var prompt = thread.QueueList[0];
        thread.QueueList.RemoveAt(0);
        if (!runs.TryGetValue(thread, out var run))
        {
            runs[thread] = run = new ThreadRun();
        }

        if (thread.Title.Length == 0)
        {
            thread.Title = HistoryReader.TitleOf(prompt.Text);
        }

        thread.EntryList.Add(new UserEntry(prompt.Text, prompt.Files, time.GetUtcNow()));
        thread.State = ChatState.Working;
        run.TurnActive = true;
        run.TurnStarted = time.GetUtcNow();
        run.TurnUsage = null;
        Touch(thread);
        hasWork = true;

        var sessionId = thread.SessionId;
        var choices = thread.Choices;
        run.Then(() => RunAsync(thread, run, sessionId, choices, prompt));
    }

    async Task RunAsync(ChatThread thread, ThreadRun run, string? sessionId, AgentChoices choices, AgentPrompt prompt)
    {
        try
        {
            if (run.Session is not { } session)
            {
                var provider = Provider(thread.ProviderId)?.Provider
                               ?? throw new AgentException("This agent is not available.");
                try
                {
                    session = await provider.StartAsync(thread.WorkingDirectory, sessionId, choices, run.Token)
                        .ConfigureAwait(false);
                }
                catch (AgentException ex) when (ex.SessionUnknown && sessionId is not null)
                {
                    Post(() => Notice(thread,
                        "The agent no longer knows this conversation; a new session starts without its history."));
                    session = await provider.StartAsync(thread.WorkingDirectory, null, choices, run.Token)
                        .ConfigureAwait(false);
                }

                if (!run.Adopt(session))
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                    return;
                }

                _ = Task.Run(() => PumpAsync(thread, run, session));
            }

            await session.SendAsync(prompt, run.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Whatever goes wrong ends the turn; otherwise the conversation would stay busy forever.
            Post(() =>
            {
                if (runs.GetValueOrDefault(thread) == run)
                {
                    EndTurn(thread, run, TurnOutcome.Failed, ex.Message);
                    Close(thread, run);
                }
            });
        }
    }

    async Task PumpAsync(ChatThread thread, ThreadRun run, IAgentSession session)
    {
        await foreach (var agentEvent in session.Events.ConfigureAwait(false))
        {
            Post(() =>
            {
                if (runs.GetValueOrDefault(thread) == run)
                {
                    Apply(thread, run, agentEvent);
                }
            });
        }

        Post(() =>
        {
            if (runs.GetValueOrDefault(thread) == run)
            {
                EndTurn(thread, run, TurnOutcome.Failed, "The agent ended.");
                Close(thread, run);
            }
        });
    }

    void Apply(ChatThread thread, ThreadRun run, AgentEvent agentEvent)
    {
        run.LastUsed = time.GetUtcNow();
        if (agentEvent is TurnEnded ended)
        {
            EndTurn(thread, run, ended.Outcome, ended.Error);
            if (ended.Outcome == TurnOutcome.Completed)
            {
                SendNext(thread);
            }

            return;
        }

        if (!Transcribe(thread.EntryList, agentEvent) && !Track(thread, run, agentEvent))
        {
            Describe(thread, agentEvent);
        }

        Touch(thread);
    }

    // What an event adds to the transcript; whether it was such an event.
    internal static bool Transcribe(List<ChatEntry> entries, AgentEvent agentEvent)
    {
        switch (agentEvent)
        {
            case TextAdded text:
                Append<AnswerEntry>(entries, text.MessageId, text.Text, static (id, t) => new(id, t));
                return true;
            case ThoughtAdded thought:
                Append<ThoughtEntry>(entries, thought.MessageId, thought.Text, static (id, t) => new(id, t));
                return true;
            case ToolChanged tool:
                Show(entries, tool.Call with { Output = ChatLimits.Clip(tool.Call.Output) });
                return true;
            case PlanChanged plan:
                Show(entries, plan.Steps);
                return true;
            case NoticeAdded notice:
                entries.Add(new NoticeEntry(notice.Text, notice.IsError));
                return true;
            default:
                return false;
        }
    }

    static void Show(List<ChatEntry> entries, ToolCall call)
    {
        if (entries.FindLast(e => e is ToolEntry tool && tool.Call.Id == call.Id) is ToolEntry known)
        {
            known.Call = call;
        }
        else
        {
            entries.Add(new ToolEntry(call));
        }
    }

    static void Show(List<ChatEntry> entries, IReadOnlyList<PlanStep> steps)
    {
        var turnStart = entries.FindLastIndex(static e => e is UserEntry);
        if (entries.Skip(turnStart + 1).OfType<PlanEntry>().FirstOrDefault() is { } current)
        {
            current.Steps = steps;
        }
        else
        {
            entries.Add(new PlanEntry(steps));
        }
    }

    // Approvals and what the turn costs; whether it was such an event.
    bool Track(ChatThread thread, ThreadRun run, AgentEvent agentEvent)
    {
        switch (agentEvent)
        {
            case ApprovalRequested approval:
                thread.ApprovalList.Add(approval);
                thread.State = ChatState.NeedsApproval;
                thread.Unread = thread != shown;
                return true;
            case ApprovalClosed closed:
                thread.ApprovalList.RemoveAll(a => a.Id == closed.Id);
                Resume(thread);
                return true;
            case UsageAdded used:
                thread.Usage += used.Usage;
                run.TurnUsage = (run.TurnUsage ?? TokenUsage.None) + used.Usage;
                Usage.Add(thread.ProviderId, used.Model ?? thread.Choices.Model, used.Usage);
                return true;
            case ContextChanged context:
                (thread.ContextUsed, thread.ContextSize) = (context.Used, context.Size);
                return true;
            default:
                return false;
        }
    }

    // What the agent says about the conversation and its plan.
    void Describe(ChatThread thread, AgentEvent agentEvent)
    {
        switch (agentEvent)
        {
            case SessionStarted started:
                thread.SessionId = started.SessionId;
                break;
            case QuotaChanged quota when Provider(thread.ProviderId) is { } state:
                state.Quota = Merge(state.Quota, quota.Quota);
                break;
            case TitleChanged title when !thread.TitleLocked:
                thread.Title = title.Title;
                break;
            case ChoicesChanged choices:
                Adopt(thread, choices.Choices);
                break;
        }
    }

    // What the agent reports as chosen; a null keeps the former choice.
    static void Adopt(ChatThread thread, AgentChoices now) => thread.Choices = new(
        now.Model ?? thread.Choices.Model, now.Effort ?? thread.Choices.Effort, now.Mode ?? thread.Choices.Mode);

    static void Append<T>(List<ChatEntry> entries, string id, string text, Func<string, string, T> create)
        where T : StreamedEntry
    {
        // Only the current turn can continue a message; agents may repeat ids across turns.
        for (var i = entries.Count - 1; i >= 0 && entries[i] is not UserEntry; i--)
        {
            if (entries[i] is T entry && entry.MessageId == id)
            {
                entry.Append(text);
                return;
            }
        }

        entries.Add(create(id, text));
    }

    static void Resume(ChatThread thread)
    {
        if (thread is { State: ChatState.NeedsApproval, ApprovalList.Count: 0 })
        {
            thread.State = ChatState.Working;
        }
    }

    void EndTurn(ChatThread thread, ThreadRun run, TurnOutcome outcome, string? error)
    {
        if (!run.TurnActive)
        {
            return;
        }

        run.TurnActive = false;
        run.LastUsed = time.GetUtcNow();
        foreach (var tool in thread.EntryList.OfType<ToolEntry>()
                     .Where(static t => t.Call.Status == ToolStatus.Running))
        {
            tool.Call = tool.Call with { Status = ToolStatus.Failed };
        }

        thread.EntryList.Add(new TurnEntry(run.LastUsed - run.TurnStarted, outcome, error) { Usage = run.TurnUsage });
        thread.ApprovalList.Clear();
        thread.State = outcome == TurnOutcome.Failed ? ChatState.Failed : ChatState.Idle;
        thread.Unread = thread != shown;
        Touch(thread);
        Save(thread);
        if (Provider(thread.ProviderId) is { } state)
        {
            RefreshQuota(state);
        }
    }

    void Notice(ChatThread thread, string text, bool isError = false)
    {
        thread.EntryList.Add(new NoticeEntry(text, isError));
        Touch(thread);
    }

    /// <summary>Ends a running answer as interrupted and the agent process behind the conversation.</summary>
    void Stop(ChatThread thread)
    {
        if (runs.TryGetValue(thread, out var run))
        {
            EndTurn(thread, run, TurnOutcome.Interrupted, null);
            Close(thread, run);
        }
    }

    void Close(ChatThread thread, ThreadRun run)
    {
        runs.Remove(thread);
        closing.RemoveAll(static task => task.IsCompleted);
        closing.Add(Task.Run(async () => await run.CloseAsync().ConfigureAwait(false)));
    }

    void EndIdleSessions(DateTimeOffset now)
    {
        foreach (var (thread, run) in runs.Where(p => !p.Value.TurnActive && now - p.Value.LastUsed >= IdleLife)
                     .ToList())
        {
            Close(thread, run);
        }
    }

    /// <summary>The agent behind one conversation while it is in use.</summary>
    sealed class ThreadRun
    {
        readonly Lock gate = new();
        readonly CancellationTokenSource cancel = new();
        Task chain = Task.CompletedTask;
        bool closed;

        public IAgentSession? Session { get; private set; }

        public CancellationToken Token => cancel.Token;

        public bool TurnActive { get; set; }

        public DateTimeOffset TurnStarted { get; set; }

        public DateTimeOffset LastUsed { get; set; }

        public TokenUsage? TurnUsage { get; set; }

        /// <summary>Runs after what was asked of the session before.</summary>
        public void Then(Func<Task> next) => chain = chain.ContinueWith(_ => next(), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();

        public bool Adopt(IAgentSession session)
        {
            lock (gate)
            {
                if (!closed)
                {
                    Session = session;
                }

                return !closed;
            }
        }

        public async Task CloseAsync()
        {
            IAgentSession? session;
            lock (gate)
            {
                closed = true;
                session = Session;
            }

            await cancel.CancelAsync().ConfigureAwait(false);
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

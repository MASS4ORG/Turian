using Microsoft.Agents.AI;

namespace Gaya.Ai.Api;

/// <summary>One conversation with a model API: an agent run per message over the stored history.</summary>
sealed partial class ApiSession : IAgentSession, IToolGate
{
    static readonly string[] ImageTypes = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    readonly Channel<AgentEvent> events = Channel.CreateUnbounded<AgentEvent>();
    readonly Dictionary<string, TaskCompletionSource<bool>> approvals = [];
    readonly Lock gate = new();
    readonly ApiProvider provider;
    readonly ApiHost host;
    readonly ApiHistory store;
    readonly string id;
    readonly SessionRecord record;
    readonly ApiTools tools;
    readonly string instructions;
    CancellationTokenSource? stop;
    Task turn = Task.CompletedTask;
    // Cleared before TurnEnded is sent: the task still runs then, and the next message may already be on its way.
    bool answering;

    public ApiSession(ApiProvider provider, ApiHost host, ApiHistory store, string id, string folder,
        SessionRecord record)
    {
        this.provider = provider;
        this.host = host;
        this.store = store;
        this.id = id;
        this.record = record;
        tools = new ApiTools(new ToolPaths(folder), this, host);
        // Nothing that changes between turns: the models cache and check the start of a conversation.
        instructions = $"""
            You are the coding assistant of the Gaya editor, working in {folder} on {Environment.OSVersion.Platform}.
            Read files before you change them. Keep changes small and answers short.
            Some tools ask the user first; when the user refuses, do not try another way.
            """;
    }

    public IAsyncEnumerable<AgentEvent> Events => events.Reader.ReadAllAsync();

    public string Mode => record.Mode is "plan" or "edit" ? record.Mode : ApiTools.Ask;

    public void Announce() => Emit(new SessionStarted(id));

    public Task SendAsync(AgentPrompt prompt, CancellationToken cancellation = default)
    {
        lock (gate)
        {
            if (answering && !turn.IsCompleted)
            {
                throw new AgentException("The model is still answering.");
            }

            provider.Check();
            var message = Message(prompt);
            stop?.Dispose();
            stop = new CancellationTokenSource();
            var token = stop.Token;
            answering = true;
            turn = Task.Run(() => TurnAsync(message, token), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public async Task InterruptAsync(CancellationToken cancellation = default)
    {
        CancellationTokenSource? running;
        lock (gate)
        {
            running = turn.IsCompleted ? null : stop;
        }

        if (running is not null)
        {
            await running.CancelAsync().ConfigureAwait(false);
        }
    }

    public Task ConfigureAsync(AgentChoices choices, CancellationToken cancellation = default)
    {
        if (choices.Mode is not (null or "plan" or ApiTools.Ask or "edit"))
        {
            throw new AgentException("This agent does not have that mode.");
        }

        record.Apply(choices);
        Emit(new ChoicesChanged(new AgentChoices(record.Model, record.Effort, record.Mode)));
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await InterruptAsync().ConfigureAwait(false);
        await turn.ConfigureAwait(false);
        stop?.Dispose();
        events.Writer.TryComplete();
    }

    public void Show(ToolCall call) => Emit(new ToolChanged(call));

    public async Task<bool> ApproveAsync(string toolCallId, string title, string detail,
        CancellationToken cancellation)
    {
        var request = Guid.NewGuid().ToString("N");
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (approvals)
        {
            approvals[request] = answer;
        }

        Emit(new ApprovalRequested(request, toolCallId, title, detail,
            [new("allow", "Allow", ApprovalAnswer.Allow), new("deny", "Deny", ApprovalAnswer.Deny)],
            option =>
            {
                answer.TrySetResult(option == "allow");
                return Task.CompletedTask;
            }));
        try
        {
            return await answer.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            // A late answer to an interrupted request must not count.
            answer.TrySetResult(false);
            lock (approvals)
            {
                approvals.Remove(request);
            }

            Emit(new ApprovalClosed(request));
        }
    }

    void Emit(AgentEvent agentEvent) => events.Writer.TryWrite(agentEvent);

    static ChatMessage Message(AgentPrompt prompt)
    {
        var text = new StringBuilder(prompt.Text);
        var images = new List<AIContent>();
        foreach (var file in prompt.Files)
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (ImageTypes.Contains(extension) && File.Exists(file))
            {
                var type = extension is ".jpg" ? "jpeg" : extension[1..];
                images.Add(new DataContent(File.ReadAllBytes(file), $"image/{type}"));
            }
            else
            {
                text.Append(" @").Append(file);
            }
        }

        return new ChatMessage(ChatRole.User, [new TextContent(text.ToString()), .. images]);
    }
}

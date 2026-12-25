using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Gaya.Ai.Tests;

/// <summary>An agent program in memory: what is written to it drives what it prints.</summary>
sealed class FakeLines(ProcessLaunch launch, Action<FakeLines, JsonObject> script) : IAgentLines
{
    readonly Channel<string> output = Channel.CreateUnbounded<string>();
    readonly List<JsonObject> written = [];

    public ProcessLaunch Launch => launch;

    public bool Disposed { get; private set; }

    public string ErrorTail { get; set; } = string.Empty;

    public IReadOnlyList<JsonObject> Written
    {
        get
        {
            lock (written)
            {
                return [.. written];
            }
        }
    }

    public void Push(string line) => output.Writer.TryWrite(line);

    public void End(string error = "")
    {
        ErrorTail = error;
        output.Writer.TryComplete();
    }

    public async Task<string?> ReadLineAsync(CancellationToken cancellation = default) =>
        await output.Reader.WaitToReadAsync(cancellation) && output.Reader.TryRead(out var line) ? line : null;

    public Task WriteLineAsync(string line, CancellationToken cancellation = default)
    {
        var message = (JsonObject)JsonNode.Parse(line)!;
        lock (written)
        {
            written.Add(message);
        }

        script(this, message);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        output.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}

/// <summary>A computer on which every agent program is a script.</summary>
sealed class FakeComputer(Action<FakeLines, JsonObject> script)
{
    public List<FakeLines> Started { get; } = [];

    public FakeLines Last => Started[^1];

    public AgentHost Host => new()
    {
        Find = static name => $"/fake/{name}",
        Variable = static _ => null,
        Start = launch =>
        {
            var lines = new FakeLines(launch, script);
            lock (Started)
            {
                Started.Add(lines);
            }

            return lines;
        },
    };
}

/// <summary>What a scripted agent keeps itself.</summary>
sealed class ScriptedHistory : IAgentHistory
{
    public List<StoredChat> Chats { get; } = [];

    public List<ChatEntry> Entries { get; } = [];

    public List<string> Deleted { get; } = [];

    public string? Refusal { get; set; }

    public Task<IReadOnlyList<StoredChat>> ListAsync(string folder, CancellationToken cancellation = default) =>
        Answer<IReadOnlyList<StoredChat>>([.. Chats]);

    public Task<IReadOnlyList<ChatEntry>> ReadAsync(string folder, string sessionId,
        CancellationToken cancellation = default) => Answer<IReadOnlyList<ChatEntry>>([.. Entries]);

    public Task DeleteAsync(string folder, string sessionId, CancellationToken cancellation = default)
    {
        Deleted.Add(sessionId);
        Chats.RemoveAll(c => c.SessionId == sessionId);
        return Answer(true);
    }

    Task<T> Answer<T>(T value) =>
        Refusal is { } refusal ? Task.FromException<T>(new AgentException(refusal)) : Task.FromResult(value);
}

/// <summary>Reads a session's events one kind at a time.</summary>
sealed class EventReader(IAgentSession session)
{
    readonly IAsyncEnumerator<AgentEvent> events = session.Events.GetAsyncEnumerator();

    public List<AgentEvent> All { get; } = [];

    public async Task<T> Next<T>() where T : AgentEvent
    {
        while (await events.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)))
        {
            All.Add(events.Current);
            if (events.Current is T wanted)
            {
                return wanted;
            }
        }

        throw new InvalidOperationException($"The session ended without {typeof(T).Name}.");
    }
}

/// <summary>A clock the test moves.</summary>
sealed class FakeClock : TimeProvider
{
    DateTimeOffset now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan time) => now += time;
}

/// <summary>A temporary folder removed with the test.</summary>
sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("gaya-ai-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

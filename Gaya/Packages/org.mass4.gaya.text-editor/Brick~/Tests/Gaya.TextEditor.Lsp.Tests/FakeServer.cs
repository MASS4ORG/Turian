using System.IO.Pipelines;

namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>One message the fake server received: a request or notification with its method, parameters and
/// id.</summary>
public sealed record Message(string? Method, JsonElement? Id, JsonElement Params)
{
    /// <summary>Reads a member of the parameters, at a dotted path such as <c>textDocument.uri</c>.</summary>
    public JsonElement At(string path)
    {
        var node = Params;
        foreach (var part in path.Split('.'))
        {
            node = int.TryParse(part, out var index) ? node[index] : node.GetProperty(part);
        }
        return node;
    }
}

/// <summary>A language server in the test's own process: it reads framed JSON-RPC from the client over pipes, records
/// every message, answers requests from scripted handlers and can send requests and notifications of its own.</summary>
public sealed class FakeServer : IAsyncDisposable
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    readonly Pipe toClient = new();
    readonly Pipe fromClient = new();
    readonly MessageFraming framing;
    readonly Lock gate = new();
    readonly List<Message> received = [];
    readonly List<(Func<Message, bool> Match, TaskCompletionSource<Message> Done)> waiters = [];
    readonly Dictionary<string, Func<Message, Task<JsonNode?>>> handlers = new(StringComparer.Ordinal);
    readonly Dictionary<int, TaskCompletionSource<JsonElement>> answers = [];
    readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task loop;
    int nextId = 1000;
    int crashed;

    public FakeServer(JsonNode? capabilities = null)
    {
        Capabilities = capabilities ?? new JsonObject();
        framing = new MessageFraming(fromClient.Reader.AsStream(), toClient.Writer.AsStream());
        ClientInput = toClient.Reader.AsStream();
        ClientOutput = fromClient.Writer.AsStream();
        loop = Task.Run(ReadAsync);
    }

    /// <summary>The capabilities this server answers <c>initialize</c> with.</summary>
    public JsonNode Capabilities { get; set; }

    /// <summary>Whether the server answers <c>initialize</c>; a silent one lets the client's wait run out.</summary>
    public bool AnswersInitialize { get; set; } = true;

    /// <summary>Whether the server ends itself when it receives <c>exit</c>, as a well behaved one does.</summary>
    public bool ExitsOnExit { get; set; } = true;

    /// <summary>What the client reads.</summary>
    public Stream ClientInput { get; }

    /// <summary>What the client writes.</summary>
    public Stream ClientOutput { get; }

    /// <summary>Completes once the server ended, by <c>exit</c> or by <see cref="Crash"/>.</summary>
    public Task Exited => exited.Task;

    public IReadOnlyList<Message> Received
    {
        get
        {
            lock (gate)
            {
                return [.. received];
            }
        }
    }

    public IReadOnlyList<Message> Of(string method) => [.. Received.Where(message => message.Method == method)];

    /// <summary>Answers requests of a method with the node the handler returns.</summary>
    public FakeServer Handle(string method, Func<Message, JsonNode?> handler)
    {
        handlers[method] = message => Task.FromResult(handler(message));
        return this;
    }

    public FakeServer HandleAsync(string method, Func<Message, Task<JsonNode?>> handler)
    {
        handlers[method] = handler;
        return this;
    }

    /// <summary>The first message that matches, already received or yet to come.</summary>
    public Task<Message> WaitFor(Func<Message, bool> match)
    {
        TaskCompletionSource<Message> done;
        lock (gate)
        {
            if (received.Find(message => match(message)) is { } found)
            {
                return Task.FromResult(found);
            }
            done = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add((match, done));
        }
        return done.Task.WaitAsync(Patience);
    }

    public Task<Message> WaitFor(string method, Func<Message, bool>? where = null) =>
        WaitFor(message => message.Method == method && (where?.Invoke(message) ?? true));

    /// <summary>The message that matches after the given count of earlier matches.</summary>
    public Task<Message> WaitForNth(string method, int count) => WaitFor(message =>
        message.Method == method
        && Of(method).TakeWhile(other => !ReferenceEquals(other, message)).Count() == count - 1);

    public async Task<JsonElement> RequestAsync(string method, JsonNode? parameters)
    {
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock (gate)
        {
            id = nextId++;
            answers[id] = answer;
        }
        await SendAsync(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters?.DeepClone() });
        return await answer.Task.WaitAsync(Patience);
    }

    public Task NotifyAsync(string method, JsonNode? parameters) =>
        SendAsync(new JsonObject { ["method"] = method, ["params"] = parameters?.DeepClone() });

    /// <summary>Ends the server as a crash does: the client's reads end and its writes go nowhere.</summary>
    public void Crash()
    {
        if (Interlocked.Exchange(ref crashed, 1) == 0)
        {
            toClient.Writer.Complete();
            fromClient.Reader.CancelPendingRead();
            fromClient.Reader.Complete();
            exited.TrySetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Crash();
        await loop.WaitAsync(Patience);
    }

    static bool IsClosing(Exception error) =>
        error is IOException or InvalidOperationException or ObjectDisposedException or OperationCanceledException;

    async Task SendAsync(JsonObject message)
    {
        message["jsonrpc"] = "2.0";
        await framing.WriteAsync(Encoding.UTF8.GetBytes(message.ToJsonString()));
    }

    async Task ReadAsync()
    {
        try
        {
            while (await framing.ReadAsync() is { } body)
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement.Clone();
                Receive(root);
            }
        }
        catch (Exception error) when (IsClosing(error))
        {
            // The pipes were closed under the read.
        }
    }

    void Receive(JsonElement root)
    {
        var method = root.TryGetProperty("method", out var name) ? name.GetString() : null;
        var id = root.TryGetProperty("id", out var found) ? found : (JsonElement?)null;
        if (method is null)
        {
            Complete(root, id);
            return;
        }
        var message = new Message(method, id, root.TryGetProperty("params", out var parameters) ? parameters : default);
        List<TaskCompletionSource<Message>> done = [];
        lock (gate)
        {
            received.Add(message);
            waiters.RemoveAll(waiter =>
            {
                if (!waiter.Match(message))
                {
                    return false;
                }
                done.Add(waiter.Done);
                return true;
            });
        }
        done.ForEach(waiter => waiter.TrySetResult(message));
        if (id is { } requestId)
        {
            _ = AnswerAsync(message, requestId);
        }
        else if (method == LspMethods.Exit && ExitsOnExit)
        {
            Crash();
        }
    }

    void Complete(JsonElement root, JsonElement? id)
    {
        TaskCompletionSource<JsonElement>? answer = null;
        lock (gate)
        {
            if (id is { ValueKind: JsonValueKind.Number } number && answers.Remove(number.GetInt32(), out var found))
            {
                answer = found;
            }
        }
        if (root.TryGetProperty("error", out var error))
        {
            var code = error.GetProperty("code").GetInt32();
            answer?.TrySetException(new JsonRpcException(code, error.GetProperty("message").GetString()!));
            return;
        }
        answer?.TrySetResult(root.TryGetProperty("result", out var result) ? result : default);
    }

    async Task AnswerAsync(Message request, JsonElement id)
    {
        if (request.Method == LspMethods.Initialize && !AnswersInitialize)
        {
            return;
        }
        try
        {
            var body = new JsonObject { ["id"] = JsonNode.Parse(id.GetRawText()) };
            try
            {
                body["result"] = request.Method == LspMethods.Initialize
                    ? new JsonObject
                    {
                        ["capabilities"] = Capabilities.DeepClone(),
                        ["serverInfo"] = new JsonObject { ["name"] = "fake" },
                    }
                    : handlers.TryGetValue(request.Method!, out var handler) ? await handler(request) : null;
            }
            catch (JsonRpcException failure)
            {
                body["error"] = new JsonObject { ["code"] = failure.Code, ["message"] = failure.Message };
            }
            await SendAsync(body);
        }
        catch (Exception error) when (IsClosing(error))
        {
            // The client went away before the answer.
        }
    }
}

/// <summary>The transport of a <see cref="FakeServer"/>, remembering whether it was disposed (killed).</summary>
public sealed class FakeTransport(FakeServer server) : IServerTransport
{
    public Stream Input => server.ClientInput;

    public Stream Output => server.ClientOutput;

    public Task Exited => server.Exited;

    public bool Killed { get; private set; }

    public ValueTask DisposeAsync()
    {
        Killed = true;
        server.Crash();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Hands out a new fake server for every launch.</summary>
public sealed class FakeTransportFactory(Func<int, FakeServer> create) : IServerTransportFactory
{
    readonly List<(FakeServer Server, FakeTransport Transport)> started = [];
    readonly List<(int Count, TaskCompletionSource Done)> launchWaiters = [];

    public int Launches => Started.Count;

    public IReadOnlyList<(FakeServer Server, FakeTransport Transport)> Started
    {
        get
        {
            lock (started)
            {
                return [.. started];
            }
        }
    }

    public Func<ProcessLaunch, Exception?>? Fail { get; set; }

    /// <summary>Completes once at least that many servers were started.</summary>
    public Task WaitForLaunchAsync(int count)
    {
        lock (started)
        {
            if (started.Count >= count)
            {
                return Task.CompletedTask;
            }
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            launchWaiters.Add((count, done));
            return done.Task.WaitAsync(FakeServer.Patience);
        }
    }

    public Task<IServerTransport> StartAsync(
        ProcessLaunch launch, Action<string> onErrorLine, CancellationToken cancellation)
    {
        if (Fail?.Invoke(launch) is { } failure)
        {
            throw failure;
        }
        var server = create(Launches + 1);
        var transport = new FakeTransport(server);
        lock (started)
        {
            started.Add((server, transport));
            launchWaiters.RemoveAll(waiter =>
            {
                if (waiter.Count > started.Count)
                {
                    return false;
                }
                waiter.Done.TrySetResult();
                return true;
            });
        }
        onErrorLine("fake server started");
        return Task.FromResult<IServerTransport>(transport);
    }
}

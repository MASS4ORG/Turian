using System.Buffers;
using System.Collections.Concurrent;

namespace Gaya.TextEditor.Protocol;

/// <summary>One end of a Debug Adapter Protocol conversation over a pair of streams: every message carries a sequence number,
/// responses are matched to requests by it, and either end may ask (an adapter asks its client to run a program in a terminal).
/// Incoming messages are handled on one reader loop in arrival order, so an event handler must not block waiting for a reply.</summary>
public sealed class DapConnection : IAsyncDisposable
{
    readonly MessageFraming framing;
    readonly JsonSerializerContext context;
    readonly Action<string>? log;
    readonly MessageLoop loop;
    readonly PendingRequests<JsonElement> pending = new();
    readonly ConcurrentDictionary<string, Func<JsonElement, Task<object?>>> requestHandlers = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Action<JsonElement>> eventHandlers = new(StringComparer.Ordinal);

    /// <summary>A connection that reads <paramref name="input"/> and writes <paramref name="output"/>, neither owned; typed payloads
    /// go through <paramref name="context"/> (<see cref="DapJsonContext.Default"/> when null) and failures are reported to <paramref name="log"/>.</summary>
    public DapConnection(Stream input, Stream output, JsonSerializerContext? context = null, Action<string>? log = null)
    {
        framing = new MessageFraming(input, output);
        this.context = context ?? DapJsonContext.Default;
        this.log = log;
        loop = new MessageLoop(framing, Receive, OnClosed, log);
    }

    /// <summary>Completes, never faulted, when the other end closes its stream, the conversation breaks, or this end is disposed.</summary>
    public Task Completion => loop.Completion;

    /// <summary>Why the conversation ended: null for a clean end of the stream or a disposal, else the failure that broke it.</summary>
    public Exception? CloseReason => loop.CloseReason;

    /// <summary>Raised once when the conversation ends, with the reason (null when clean), on the thread that noticed.</summary>
    public event Action<Exception?>? Closed;

    /// <summary>Raised on the reader loop for an event that has no handler of its own, with its name and body.</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>Starts the reader loop; call after registering the handlers that must see the first messages.</summary>
    public void Start() => loop.Start();

    /// <summary>Answers requests of <paramref name="command"/> from the other end with what the handler returns, or with a failure
    /// when it throws; the handler runs on the reader loop only up to its first await.</summary>
    public void OnRequest(string command, Func<JsonElement, Task<object?>> handler) => requestHandlers[command] = handler;

    /// <summary>As <see cref="OnRequest(string, Func{JsonElement, Task{object}})"/>, with the arguments read as <typeparamref name="TArguments"/>.</summary>
    public void OnRequest<TArguments>(string command, Func<TArguments, Task<object?>> handler) =>
        requestHandlers[command] = arguments => handler(JsonPayload.Read<TArguments>(arguments, context));

    /// <summary>Handles events named <paramref name="name"/> on the reader loop, in the order they arrived.</summary>
    public void OnEvent(string name, Action<JsonElement> handler) => eventHandlers[name] = handler;

    /// <summary>As <see cref="OnEvent(string, Action{JsonElement})"/>, with the body read as <typeparamref name="TBody"/>.</summary>
    public void OnEvent<TBody>(string name, Action<TBody> handler) =>
        eventHandlers[name] = body => handler(JsonPayload.Read<TBody>(body, context));

    /// <summary>Sends a request and waits for its response body, an empty object where the response has none.</summary>
    /// <exception cref="DapException">The other end answered with a failure, or the connection ended.</exception>
    public async Task<JsonElement> RequestAsync(string command, object? arguments = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var (seq, answer) = pending.Add(command);
        using var registration = cancellation.Register(() => pending.Forget(seq, cancellation));
        try
        {
            await Send(writer => WriteRequest(writer, seq, command, arguments), cancellation).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            pending.Fail(seq, label => error is IOException or ObjectDisposedException ? ClosedFailure(label, error) : error);
        }
        return await answer.ConfigureAwait(false);
    }

    /// <summary>Sends a request and reads its response body as <typeparamref name="TResponse"/>.</summary>
    public async Task<TResponse> RequestAsync<TResponse>(string command, object? arguments = null, CancellationToken cancellation = default) =>
        JsonPayload.Read<TResponse>(await RequestAsync(command, arguments, cancellation).ConfigureAwait(false), context);

    /// <summary>Sends an event, as an adapter does; a client uses it for none of the standard ones.</summary>
    public Task SendEventAsync(string name, object? body = null, CancellationToken cancellation = default) =>
        Send(writer =>
        {
            writer.WriteNumber("seq"u8, pending.NextId());
            writer.WriteString("type"u8, "event"u8);
            writer.WriteString("event"u8, name);
            WriteBody(writer, body);
        }, cancellation).AsTask();

    /// <summary>Ends the conversation: stops the reader, fails every pending request, and leaves the streams to their owner.</summary>
    public async ValueTask DisposeAsync() => await loop.StopAsync().ConfigureAwait(false);

    static DapException ClosedFailure(string command, Exception? reason) =>
        new(command, "The connection closed" + (reason is null ? string.Empty : $" ({reason.Message})"));

    void OnClosed(Exception? reason)
    {
        pending.End(command => ClosedFailure(command, reason));
        Closed?.Invoke(reason);
    }

    ValueTask Send(Action<Utf8JsonWriter> write, CancellationToken cancellation)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        return framing.WriteAsync(buffer.WrittenMemory, cancellation);
    }

    void WriteBody(Utf8JsonWriter writer, object? body)
    {
        if (body is not null)
        {
            writer.WritePropertyName("body"u8);
            JsonPayload.Write(writer, body, context);
        }
    }

    void WriteRequest(Utf8JsonWriter writer, int seq, string command, object? arguments)
    {
        writer.WriteNumber("seq"u8, seq);
        writer.WriteString("type"u8, "request"u8);
        writer.WriteString("command"u8, command);
        if (arguments is not null)
        {
            writer.WritePropertyName("arguments"u8);
            JsonPayload.Write(writer, arguments, context);
        }
    }

    void Receive(byte[] body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException error)
        {
            log?.Invoke($"A message that is not JSON was dropped: {error.Message}");
            return;
        }
        using (document)
        {
            var root = document.RootElement;
            switch (JsonPayload.Text(root, "type"))
            {
                case "response":
                    Complete(root);
                    break;
                case "request":
                    StartRequest(root);
                    break;
                case "event":
                    Raise(JsonPayload.Text(root, "event") ?? string.Empty, JsonPayload.Find(root, "body") ?? JsonPayload.EmptyObject);
                    break;
                default:
                    log?.Invoke("A message of no known type was dropped");
                    break;
            }
        }
    }

    void Raise(string name, JsonElement body)
    {
        if (eventHandlers.TryGetValue(name, out var handler))
        {
            handler(body);
        }
        else
        {
            EventReceived?.Invoke(name, body);
        }
    }

    void Complete(JsonElement root)
    {
        if (JsonPayload.Int(root, "request_seq") is not { } seq)
        {
            log?.Invoke("A response without a request_seq was dropped");
            return;
        }
        var body = JsonPayload.Find(root, "body") ?? JsonPayload.EmptyObject;
        if (JsonPayload.Find(root, "success") is { ValueKind: JsonValueKind.True })
        {
            pending.Answer(seq, body);
            return;
        }
        pending.Fail(seq, label => Failure(root, body, label));
    }

    static DapException Failure(JsonElement root, JsonElement body, string label) =>
        new(JsonPayload.Text(root, "command") ?? label, ErrorFormat(body) ?? JsonPayload.Text(root, "message") ?? "The request failed", body);

    static string? ErrorFormat(JsonElement body) =>
        JsonPayload.Find(body, "error") is { } error ? JsonPayload.Text(error, "format") : null;

    void StartRequest(JsonElement root)
    {
        if (JsonPayload.Int(root, "seq") is not { } requestSeq)
        {
            log?.Invoke("A request without a seq was dropped");
            return;
        }
        var command = JsonPayload.Text(root, "command") ?? string.Empty;
        var arguments = JsonPayload.Find(root, "arguments") ?? JsonPayload.EmptyObject;
        _ = requestHandlers.TryGetValue(command, out var handler)
            ? AnswerAsync(requestSeq, command, handler, arguments)
            : Reply(requestSeq, command, null, $"Unsupported request '{command}'");
    }

    async Task AnswerAsync(int requestSeq, string command, Func<JsonElement, Task<object?>> handler, JsonElement arguments)
    {
        try
        {
            var result = await handler(arguments).ConfigureAwait(false);
            await Reply(requestSeq, command, result, null).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not (IOException or ObjectDisposedException))
        {
            log?.Invoke($"The handler of {command} failed: {error}");
            await Reply(requestSeq, command, null, error.Message).ConfigureAwait(false);
        }
    }

    async Task Reply(int requestSeq, string command, object? body, string? failure)
    {
        try
        {
            try
            {
                await SendReply(requestSeq, command, body, failure).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException or JsonException)
            {
                // A body that does not serialize answers as a failed handler does; nothing was written of it.
                await SendReply(requestSeq, command, null, error.Message).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            log?.Invoke($"The response to {command} was not delivered: {error.Message}");
        }
    }

    ValueTask SendReply(int requestSeq, string command, object? body, string? failure) =>
        Send(writer =>
        {
            writer.WriteNumber("seq"u8, pending.NextId());
            writer.WriteString("type"u8, "response"u8);
            writer.WriteNumber("request_seq"u8, requestSeq);
            writer.WriteBoolean("success"u8, failure is null);
            writer.WriteString("command"u8, command);
            if (failure is not null)
            {
                writer.WriteString("message"u8, failure);
            }
            else
            {
                WriteBody(writer, body);
            }
        }, CancellationToken.None);
}

/// <summary>A request the other end answered with a failure, or could not answer because the connection ended.</summary>
public sealed class DapException : Exception
{
    /// <summary>The command of the request that failed.</summary>
    public string Command { get; }

    /// <summary>The response body, which may carry an <c>error</c> message with more detail; null when the connection ended.</summary>
    public JsonElement? Body { get; }

    /// <summary>A failure of <paramref name="command"/> with the other end's reason and, when it sent one, its response body.</summary>
    public DapException(string command, string reason, JsonElement? body = null)
        : base($"{command}: {reason}")
    {
        Command = command;
        Body = body;
    }
}

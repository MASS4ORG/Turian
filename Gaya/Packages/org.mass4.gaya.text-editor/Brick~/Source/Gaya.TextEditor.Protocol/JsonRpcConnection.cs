using System.Buffers;
using System.Collections.Concurrent;

namespace Gaya.TextEditor.Protocol;

/// <summary>One end of a JSON-RPC 2.0 conversation over a pair of streams, as the Language Server Protocol speaks it. Requests are
/// numbered and answered by id; incoming messages are handled on one reader loop in arrival order, so a notification handler must
/// not block, and an async request handler runs on the loop only up to its first await.</summary>
public sealed class JsonRpcConnection : IAsyncDisposable
{
    readonly MessageFraming framing;
    readonly JsonSerializerContext context;
    readonly Action<string>? log;
    readonly MessageLoop loop;
    readonly PendingRequests<JsonElement> pending = new();
    readonly ConcurrentDictionary<string, Func<JsonElement, CancellationToken, Task<object?>>> requestHandlers = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Action<JsonElement>> notificationHandlers = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, CancellationTokenSource> incoming = new(StringComparer.Ordinal);

    /// <summary>A connection that reads <paramref name="input"/> and writes <paramref name="output"/>, neither owned; typed payloads
    /// go through <paramref name="context"/> (<see cref="LspJsonContext.Default"/> when null) and failures are reported to <paramref name="log"/>.</summary>
    public JsonRpcConnection(Stream input, Stream output, JsonSerializerContext? context = null, Action<string>? log = null)
    {
        framing = new MessageFraming(input, output);
        this.context = context ?? LspJsonContext.Default;
        this.log = log;
        loop = new MessageLoop(framing, Receive, OnClosed, log);
    }

    /// <summary>Completes, never faulted, when the other end closes its stream, the conversation breaks, or this end is disposed.</summary>
    public Task Completion => loop.Completion;

    /// <summary>Why the conversation ended: null for a clean end of the stream or a disposal, else the failure that broke it.</summary>
    public Exception? CloseReason => loop.CloseReason;

    /// <summary>Raised once when the conversation ends, with the reason (null when clean), on the thread that noticed.</summary>
    public event Action<Exception?>? Closed;

    /// <summary>Starts the reader loop; call after registering the handlers that must see the first messages.</summary>
    public void Start() => loop.Start();

    /// <summary>Answers requests of <paramref name="method"/> with whatever the handler returns, or with the error of the
    /// <see cref="JsonRpcException"/> it throws; its token is cancelled when the other end sends <c>$/cancelRequest</c>.</summary>
    public void OnRequest(string method, Func<JsonElement, CancellationToken, Task<object?>> handler) =>
        requestHandlers[method] = handler;

    /// <summary>As <see cref="OnRequest(string, Func{JsonElement, CancellationToken, Task{object}})"/>, with the parameters read as <typeparamref name="TParams"/>.</summary>
    public void OnRequest<TParams>(string method, Func<TParams, CancellationToken, Task<object?>> handler) =>
        requestHandlers[method] = (parameters, cancellation) => handler(JsonPayload.Read<TParams>(parameters, context), cancellation);

    /// <summary>Handles notifications of <paramref name="method"/> on the reader loop, in the order they arrived.</summary>
    public void OnNotification(string method, Action<JsonElement> handler) => notificationHandlers[method] = handler;

    /// <summary>As <see cref="OnNotification(string, Action{JsonElement})"/>, with the parameters read as <typeparamref name="TParams"/>.</summary>
    public void OnNotification<TParams>(string method, Action<TParams> handler) =>
        notificationHandlers[method] = parameters => handler(JsonPayload.Read<TParams>(parameters, context));

    /// <summary>Sends a request and waits for its result; cancelling the token sends <c>$/cancelRequest</c> and abandons the answer.</summary>
    /// <exception cref="JsonRpcException">The other end answered with an error, or the connection ended.</exception>
    public async Task<JsonElement> RequestAsync(string method, object? @params = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var (id, answer) = pending.Add(method);
        using var registration = cancellation.Register(() => Abandon(id, cancellation));
        try
        {
            await Send(writer => WriteRequest(writer, id, method, @params), cancellation).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            pending.Fail(id, label => error is IOException or ObjectDisposedException ? ClosedFailure(label, error) : error);
        }
        return await answer.ConfigureAwait(false);
    }

    /// <summary>Sends a request and reads its result as <typeparamref name="TResult"/>.</summary>
    public async Task<TResult> RequestAsync<TResult>(string method, object? @params = null, CancellationToken cancellation = default) =>
        JsonPayload.Read<TResult>(await RequestAsync(method, @params, cancellation).ConfigureAwait(false), context);

    /// <summary>Sends a notification, which has no answer.</summary>
    public Task NotifyAsync(string method, object? @params = null, CancellationToken cancellation = default) =>
        Send(writer => WriteNotification(writer, method, @params), cancellation).AsTask();

    /// <summary>Ends the conversation: stops the reader, fails every pending request, and leaves the streams to their owner.</summary>
    public async ValueTask DisposeAsync() => await loop.StopAsync().ConfigureAwait(false);

    static JsonRpcException ClosedFailure(string label, Exception? reason) =>
        new(JsonRpcErrorCodes.ConnectionClosed, $"{label}: the connection closed" + (reason is null ? string.Empty : $" ({reason.Message})"));

    void OnClosed(Exception? reason)
    {
        pending.End(label => ClosedFailure(label, reason));
        foreach (var source in incoming.Values)
        {
            source.Cancel();
        }
        Closed?.Invoke(reason);
    }

    void Abandon(int id, CancellationToken cancellation)
    {
        if (pending.Forget(id, cancellation))
        {
            _ = SendCancelAsync(id);
        }
    }

    async Task SendCancelAsync(int id)
    {
        try
        {
            await Send(writer => WriteNotification(writer, LspMethods.CancelRequest, new JsonObject { ["id"] = id }), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            log?.Invoke($"The cancellation of request {id} was not delivered: {error.Message}");
        }
    }

    ValueTask Send(Action<Utf8JsonWriter> write, CancellationToken cancellation)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc"u8, "2.0"u8);
            write(writer);
            writer.WriteEndObject();
        }
        return framing.WriteAsync(buffer.WrittenMemory, cancellation);
    }

    void WriteRequest(Utf8JsonWriter writer, int id, string method, object? parameters)
    {
        writer.WriteNumber("id"u8, id);
        WriteNotification(writer, method, parameters);
    }

    void WriteNotification(Utf8JsonWriter writer, string method, object? parameters)
    {
        writer.WriteString("method"u8, method);
        if (parameters is not null)
        {
            writer.WritePropertyName("params"u8);
            JsonPayload.Write(writer, parameters, context);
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
            Route(document.RootElement);
        }
    }

    void Route(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            log?.Invoke("A message that is not an object was dropped");
            return;
        }
        if (JsonPayload.Text(root, "method") is not { } method)
        {
            CompleteIfResponse(root);
            return;
        }
        var parameters = JsonPayload.Find(root, "params") ?? JsonPayload.Null;
        if (IdOf(root) is { } id)
        {
            StartRequest(id, method, parameters);
        }
        else
        {
            Notify(method, parameters);
        }
    }

    static JsonElement? IdOf(JsonElement root) => JsonPayload.Find(root, "id") is { ValueKind: not JsonValueKind.Null } id ? id : null;

    void CompleteIfResponse(JsonElement root)
    {
        if (IdOf(root) is { } id)
        {
            Complete(id, root);
        }
    }

    void Notify(string method, JsonElement parameters)
    {
        if (method == LspMethods.CancelRequest)
        {
            CancelIncoming(parameters);
        }
        else if (notificationHandlers.TryGetValue(method, out var handler))
        {
            handler(parameters);
        }
    }

    void CancelIncoming(JsonElement parameters)
    {
        if (JsonPayload.Find(parameters, "id") is { } id && incoming.TryGetValue(id.GetRawText(), out var source))
        {
            source.Cancel();
        }
    }

    void Complete(JsonElement id, JsonElement root)
    {
        if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var number))
        {
            log?.Invoke($"A response with the id {id.GetRawText()} matches no request");
            return;
        }
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var failure = ToException(error);
            pending.Fail(number, _ => failure);
        }
        else
        {
            pending.Answer(number, JsonPayload.Find(root, "result") ?? JsonPayload.Null);
        }
    }

    static JsonRpcException ToException(JsonElement error) =>
        new(JsonPayload.Int(error, "code") ?? JsonRpcErrorCodes.UnknownErrorCode, JsonPayload.Text(error, "message") ?? string.Empty,
            JsonPayload.Find(error, "data"));

    void StartRequest(JsonElement id, string method, JsonElement parameters)
    {
        if (!requestHandlers.TryGetValue(method, out var handler))
        {
            _ = Reply(id, writer => WriteError(writer, JsonRpcErrorCodes.MethodNotFound, $"Method not found: {method}", null));
            return;
        }
        var source = new CancellationTokenSource();
        var key = id.GetRawText();
        incoming[key] = source;
        _ = AnswerAsync(id, key, handler, parameters, source);
    }

    async Task AnswerAsync(JsonElement id, string key, Func<JsonElement, CancellationToken, Task<object?>> handler,
        JsonElement parameters, CancellationTokenSource source)
    {
        Action<Utf8JsonWriter> reply;
        try
        {
            var result = await handler(parameters, source.Token).ConfigureAwait(false);
            reply = writer => WriteResult(writer, result);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            reply = static writer => WriteError(writer, JsonRpcErrorCodes.RequestCancelled, "The request was cancelled", null);
        }
        catch (JsonRpcException error)
        {
            reply = writer => WriteError(writer, error.Code, error.Message, error.ErrorData);
        }
        catch (JsonException error)
        {
            reply = writer => WriteError(writer, JsonRpcErrorCodes.InvalidParams, error.Message, null);
        }
        catch (Exception error)
        {
            log?.Invoke($"The handler of {id.GetRawText()} failed: {error}");
            reply = writer => WriteError(writer, JsonRpcErrorCodes.InternalError, error.Message, null);
        }
        incoming.TryRemove(key, out _);
        await Reply(id, reply).ConfigureAwait(false);
    }

    void WriteResult(Utf8JsonWriter writer, object? result)
    {
        writer.WritePropertyName("result"u8);
        JsonPayload.Write(writer, result, context);
    }

    static void WriteError(Utf8JsonWriter writer, int code, string message, JsonElement? data)
    {
        writer.WriteStartObject("error"u8);
        writer.WriteNumber("code"u8, code);
        writer.WriteString("message"u8, message);
        if (data is { } extra)
        {
            writer.WritePropertyName("data"u8);
            extra.WriteTo(writer);
        }
        writer.WriteEndObject();
    }

    async Task Reply(JsonElement id, Action<Utf8JsonWriter> body)
    {
        try
        {
            try
            {
                await SendReply(id, body).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException or JsonException)
            {
                // A result that does not serialize is answered as a failed handler is; nothing was written of it.
                await SendReply(id, writer => WriteError(writer, JsonRpcErrorCodes.InternalError, error.Message, null)).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            log?.Invoke($"The answer to {id.GetRawText()} was not delivered: {error.Message}");
        }
    }

    ValueTask SendReply(JsonElement id, Action<Utf8JsonWriter> body) =>
        Send(writer =>
        {
            writer.WritePropertyName("id"u8);
            id.WriteTo(writer);
            body(writer);
        }, CancellationToken.None);
}

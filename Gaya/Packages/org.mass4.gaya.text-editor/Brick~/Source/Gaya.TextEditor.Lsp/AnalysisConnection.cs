namespace Gaya.TextEditor.Lsp;

/// <summary>A server started for one analysis as its definition sees it: a connection on which any number of listeners
/// may hear the same notification.</summary>
sealed class AnalysisConnection(JsonRpcConnection connection, ILogger logger) : ILanguageServerConnection
{
    readonly Lock gate = new();
    readonly Dictionary<string, List<Action<JsonElement?>>> listeners = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<JsonElement?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellation)
    {
        var result = await connection.RequestAsync(method, parameters, cancellation).ConfigureAwait(false);
        return result.ValueKind == JsonValueKind.Null ? null : result;
    }

    /// <inheritdoc />
    public Task NotifyAsync(string method, JsonNode? parameters) => connection.NotifyAsync(method, parameters);

    /// <inheritdoc />
    public IDisposable OnNotification(string method, Action<JsonElement?> handler)
    {
        lock (gate)
        {
            if (!listeners.TryGetValue(method, out var handlers))
            {
                listeners[method] = handlers = [];
                connection.OnNotification(method, element => Dispatch(method, element));
            }
            handlers.Add(handler);
        }
        return new Subscription(() =>
        {
            lock (gate)
            {
                listeners[method].Remove(handler);
            }
        });
    }

    void Dispatch(string method, JsonElement element)
    {
        Action<JsonElement?>[] handlers;
        lock (gate)
        {
            handlers = [.. listeners[method]];
        }
        foreach (var handler in handlers)
        {
            try
            {
                handler(element.ValueKind == JsonValueKind.Null ? null : element);
            }
            catch (Exception error)
            {
                logger.LogError(error, "A handler of {Method} failed", method);
            }
        }
    }

    sealed class Subscription(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }
}

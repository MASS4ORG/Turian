namespace Gaya.TextEditor.Lsp;

/// <summary>One run of a server: its transport, its connection and what it supports. A restart makes a new
/// session.</summary>
sealed class LspSession : IAsyncDisposable
{
    int closed;

    public LspSession(IServerTransport transport, JsonRpcConnection connection)
    {
        Transport = transport;
        Connection = connection;
    }

    public IServerTransport Transport { get; }

    public JsonRpcConnection Connection { get; }

    public ServerFeatures Features { get; } = new();

    public bool IsClosed => Volatile.Read(ref closed) != 0;

    /// <summary>Marks the session as over, so documents stop sending to it.</summary>
    public void MarkClosed() => Interlocked.Exchange(ref closed, 1);

    public async ValueTask DisposeAsync()
    {
        MarkClosed();
        await Connection.DisposeAsync().ConfigureAwait(false);
        await Transport.DisposeAsync().ConfigureAwait(false);
    }
}

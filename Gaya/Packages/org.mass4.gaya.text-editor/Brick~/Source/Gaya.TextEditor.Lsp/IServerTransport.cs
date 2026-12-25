namespace Gaya.TextEditor.Lsp;

/// <summary>The two byte streams a language server speaks over and the end of its life; disposing it ends the server
/// for good, by force when it is still running.</summary>
public interface IServerTransport : IAsyncDisposable
{
    /// <summary>What the client reads: the server's standard output.</summary>
    Stream Input { get; }

    /// <summary>What the client writes: the server's standard input.</summary>
    Stream Output { get; }

    /// <summary>Completes, never faulted, once the server has ended, on its own or because it was disposed.</summary>
    Task Exited { get; }
}

/// <summary>Starts the server of a launch, so a client can run against a process or against a stand-in.</summary>
public interface IServerTransportFactory
{
    /// <summary>Starts the server and returns its streams.</summary>
    /// <param name="launch">The program and arguments to run.</param>
    /// <param name="onErrorLine">Receives each line the server writes to its error stream.</param>
    /// <param name="cancellation">Cancels the start.</param>
    Task<IServerTransport> StartAsync(ProcessLaunch launch, Action<string> onErrorLine, CancellationToken cancellation);
}

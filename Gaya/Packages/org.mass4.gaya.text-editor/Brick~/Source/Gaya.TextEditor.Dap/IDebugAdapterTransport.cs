namespace Gaya.TextEditor.Dap;

/// <summary>The two byte streams a debug adapter speaks over and the end of its life; disposing it ends the adapter for good,
/// by force when it is still running, and may be repeated.</summary>
public interface IDebugAdapterTransport : IAsyncDisposable
{
    /// <summary>What the client reads: the adapter's standard output.</summary>
    Stream Input { get; }

    /// <summary>What the client writes: the adapter's standard input.</summary>
    Stream Output { get; }

    /// <summary>Completes, never faulted, once the adapter has ended, on its own or because it was disposed.</summary>
    Task Exited { get; }
}

/// <summary>The program that is a debug adapter and how to start it.</summary>
/// <param name="FileName">The executable.</param>
/// <param name="Arguments">Its arguments, one entry each.</param>
/// <param name="WorkingDirectory">The folder to run it in; the host's when null.</param>
/// <param name="Environment">Variables to add to or replace in the host's environment.</param>
public sealed record DebugAdapterLaunch(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null);

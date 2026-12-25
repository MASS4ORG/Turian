namespace Gaya.Terminal;

/// <summary>A child process behind a pseudoterminal.</summary>
interface IPseudoTerminal : IDisposable
{
    /// <summary>What the program prints; a read blocks, and returns zero once nothing more can come.</summary>
    Stream Output { get; }

    int ProcessId { get; }

    /// <summary>The exit code, or 128 plus the signal that ended the process.</summary>
    Task<int> Exited { get; }

    /// <summary>Sends input, blocking while the program does not read.</summary>
    void Write(ReadOnlySpan<byte> data);

    void Resize(int columns, int rows, int widthPx, int heightPx);

    void Kill();
}

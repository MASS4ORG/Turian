using System.Text;
using System.Threading.Channels;

namespace Gaya.TextEditor.Protocol.Tests;

/// <summary>One direction of an in-memory duplex stream: bytes written come out of reads in order, until it is completed.</summary>
public sealed class PipeStream : Stream
{
    readonly Channel<byte[]> chunks = Channel.CreateUnbounded<byte[]>();
    byte[] current = [];
    int position;

    /// <summary>Ends the stream: reads return zero once the written bytes are consumed.</summary>
    public void Complete() => chunks.Writer.TryComplete();

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (position >= current.Length)
        {
            if (!await chunks.Reader.WaitToReadAsync(cancellationToken))
            {
                return 0;
            }
            current = await chunks.Reader.ReadAsync(cancellationToken);
            position = 0;
        }
        var count = Math.Min(buffer.Length, current.Length - position);
        current.AsMemory(position, count).CopyTo(buffer);
        position += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!chunks.Writer.TryWrite(buffer.ToArray()))
        {
            throw new IOException("The pipe was completed");
        }
        return ValueTask.CompletedTask;
    }

    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>A stream whose reads never finish and ignore cancellation, like a pipe of a process that does not exit.</summary>
public sealed class StubbornStream : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        new(new TaskCompletionSource<int>().Task);

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A pair of pipes joining the connection under test (local) to the test acting as its peer (remote).</summary>
public sealed class Wire
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>What the local connection reads.</summary>
    public PipeStream RemoteToLocal { get; } = new();

    /// <summary>What the local connection writes.</summary>
    public PipeStream LocalToRemote { get; } = new();

    /// <summary>The remote end's view: reads what the local end wrote, writes what the local end reads.</summary>
    public MessageFraming Remote { get; }

    public Wire() => Remote = new MessageFraming(LocalToRemote, RemoteToLocal);

    /// <summary>Sends one message from the remote end.</summary>
    public async Task SendAsync(string json) => await Remote.WriteAsync(Encoding.UTF8.GetBytes(json)).AsTask().WaitAsync(Patience);

    /// <summary>Reads the next message the local end wrote; fails the test after a wait.</summary>
    public async Task<JsonElement> ReceiveAsync()
    {
        var body = await Remote.ReadAsync().AsTask().WaitAsync(Patience);
        Assert.NotNull(body);
        return JsonDocument.Parse(body).RootElement;
    }

    /// <summary>Waits until a log written by the connection under test has a line with the text.</summary>
    public static async Task WaitForLogAsync(List<string> log, string text)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            lock (log)
            {
                if (log.Any(line => line.Contains(text, StringComparison.Ordinal)))
                {
                    return;
                }
            }
            Assert.True(DateTime.UtcNow < deadline, $"The log never said '{text}'");
            await Task.Delay(10);
        }
    }

    /// <summary>Ends what the local end reads.</summary>
    public void CloseRemote() => RemoteToLocal.Complete();
}

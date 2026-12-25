using System.Buffers.Text;
using System.Text;

namespace Gaya.TextEditor.Protocol;

/// <summary>Reads and writes the <c>Content-Length</c> framed UTF-8 messages that the Language Server and Debug Adapter Protocols
/// share. One reader and any number of writers may use an instance; writes are serialized so frames never interleave.</summary>
public sealed class MessageFraming
{
    /// <summary>The most bytes a header may take before its blank line; an end that sends more is not speaking the protocol.</summary>
    public const int MaxHeaderBytes = 64 * 1024;

    /// <summary>The longest body read, far above any real message; a larger announced length ends the conversation.</summary>
    public const long MaxBodyBytes = 256L * 1024 * 1024;

    static ReadOnlySpan<byte> HeaderEnd => "\r\n\r\n"u8;

    readonly Stream input;
    readonly Stream output;
    readonly SemaphoreSlim writeGate = new(1, 1);
    byte[] buffer = new byte[8192];
    int start;
    int end;

    /// <summary>Frames messages read from <paramref name="input"/> and written to <paramref name="output"/>; neither stream is owned.</summary>
    public MessageFraming(Stream input, Stream output)
    {
        this.input = input;
        this.output = output;
    }

    /// <summary>Reads the next message body, or null when the input ended cleanly between messages.</summary>
    /// <exception cref="InvalidDataException">The header is malformed, has no length, or announces a body above <see cref="MaxBodyBytes"/>.</exception>
    /// <exception cref="EndOfStreamException">The input ended inside a header or a body.</exception>
    public async ValueTask<byte[]?> ReadAsync(CancellationToken cancellation = default)
    {
        if (start == end)
        {
            start = end = 0;
        }
        var headerLength = await FillHeaderAsync(cancellation).ConfigureAwait(false);
        if (headerLength < 0)
        {
            return null;
        }
        var length = ParseLength(buffer.AsSpan(start, headerLength));
        start += headerLength + HeaderEnd.Length;
        var body = new byte[length];
        var buffered = (int)Math.Min(length, end - start);
        Array.Copy(buffer, start, body, 0, buffered);
        start += buffered;
        var filled = buffered;
        while (filled < length)
        {
            var read = await input.ReadAsync(body.AsMemory(filled), cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("The input ended inside a message body");
            }
            filled += read;
        }
        return body;
    }

    /// <summary>Writes one message: its header and body, flushed, with no other write in between. Cancellation only stops a write
    /// that is still waiting its turn, because a frame cut short would corrupt the stream.</summary>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> body, CancellationToken cancellation = default)
    {
        var header = new byte[40];
        "Content-Length: "u8.CopyTo(header);
        Utf8Formatter.TryFormat(body.Length, header.AsSpan(16), out var digits);
        HeaderEnd.CopyTo(header.AsSpan(16 + digits));
        await writeGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(header.AsMemory(0, 16 + digits + HeaderEnd.Length), CancellationToken.None).ConfigureAwait(false);
            await output.WriteAsync(body, CancellationToken.None).ConfigureAwait(false);
            await output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    /// <summary>The body length a header announces: its <c>Content-Length</c> line in any case, other lines ignored.</summary>
    public static long ParseLength(ReadOnlySpan<byte> header)
    {
        var lines = header;
        while (lines.Length > 0)
        {
            if (TryLengthValue(NextLine(ref lines), out var value))
            {
                return ToLength(value);
            }
        }
        throw new InvalidDataException("A message header has no Content-Length line");
    }

    static ReadOnlySpan<byte> NextLine(ref ReadOnlySpan<byte> lines)
    {
        var next = lines.IndexOf("\r\n"u8);
        var line = next < 0 ? lines : lines[..next];
        lines = next < 0 ? [] : lines[(next + 2)..];
        return line;
    }

    static bool TryLengthValue(ReadOnlySpan<byte> line, out ReadOnlySpan<byte> value)
    {
        var colon = line.IndexOf((byte)':');
        if (colon > 0 && Ascii.EqualsIgnoreCase(line[..colon][Ascii.Trim(line[..colon])], "Content-Length"u8))
        {
            value = line[(colon + 1)..];
            value = value[Ascii.Trim(value)];
            return true;
        }
        value = default;
        return false;
    }

    static long ToLength(ReadOnlySpan<byte> value)
    {
        if (value.Length == 0 || value.ContainsAnyExceptInRange((byte)'0', (byte)'9')
            || !Utf8Parser.TryParse(value, out long length, out var read) || read != value.Length)
        {
            throw new InvalidDataException($"The Content-Length value '{Encoding.ASCII.GetString(value)}' is not a length");
        }
        return length > MaxBodyBytes
            ? throw new InvalidDataException($"A message of {length} bytes is over the {MaxBodyBytes} bytes read of one")
            : length;
    }

    /// <summary>Reads until the buffer holds a whole header; gives its length without the blank line, or -1 at a clean end.</summary>
    async ValueTask<int> FillHeaderAsync(CancellationToken cancellation)
    {
        var searched = 0;
        while (true)
        {
            var span = buffer.AsSpan(start, end - start);
            var at = span[Math.Max(0, searched - HeaderEnd.Length + 1)..].IndexOf(HeaderEnd);
            if (at >= 0)
            {
                return Math.Max(0, searched - HeaderEnd.Length + 1) + at;
            }
            if (span.Length >= MaxHeaderBytes)
            {
                throw new InvalidDataException($"A message header ran past {MaxHeaderBytes} bytes without its blank line");
            }
            searched = span.Length;
            if (end == buffer.Length)
            {
                MakeRoom();
            }
            var read = await input.ReadAsync(buffer.AsMemory(end), cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                return end == start ? -1 : throw new EndOfStreamException("The input ended inside a message header");
            }
            end += read;
        }
    }

    void MakeRoom()
    {
        if (start > 0)
        {
            Buffer.BlockCopy(buffer, start, buffer, 0, end - start);
            end -= start;
            start = 0;
        }
        else
        {
            Array.Resize(ref buffer, buffer.Length * 2);
        }
    }
}

using System.Text;

namespace Gaya.TextEditor.Protocol.Tests;

public sealed class MessageFramingTests
{
    static byte[] Frame(string body, string extraHeader = "")
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        return [.. Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n{extraHeader}\r\n"), .. bytes];
    }

    static (MessageFraming Framing, PipeStream Input, PipeStream Output) Create()
    {
        var input = new PipeStream();
        var output = new PipeStream();
        return (new MessageFraming(input, output), input, output);
    }

    static async Task<string?> ReadTextAsync(MessageFraming framing) =>
        await framing.ReadAsync().AsTask().WaitAsync(Wire.Patience) is { } body ? Encoding.UTF8.GetString(body) : null;

    [Fact]
    public async Task ReadsAMessageSplitIntoSingleBytes()
    {
        var (framing, input, _) = Create();
        var read = ReadTextAsync(framing);
        foreach (var value in Frame("{\"a\":1}"))
        {
            await input.WriteAsync(new[] { value }, TestContext.Current.CancellationToken);
        }
        Assert.Equal("{\"a\":1}", await read);
    }

    [Fact]
    public async Task ReadsSeveralMessagesFromOneChunkInOrder()
    {
        var (framing, input, _) = Create();
        await input.WriteAsync(Frame("one").Concat(Frame("two")).Concat(Frame("three")).ToArray(), TestContext.Current.CancellationToken);
        input.Complete();
        Assert.Equal("one", await ReadTextAsync(framing));
        Assert.Equal("two", await ReadTextAsync(framing));
        Assert.Equal("three", await ReadTextAsync(framing));
        Assert.Null(await ReadTextAsync(framing));
    }

    [Fact]
    public async Task IgnoresOtherHeadersAndReadsTheNameInAnyCase()
    {
        var (framing, input, _) = Create();
        var body = Encoding.UTF8.GetBytes("hello");
        var header = $"Content-Type: application/vscode-jsonrpc; charset=utf-8\r\ncontent-length:  {body.Length} \r\n\r\n";
        await input.WriteAsync(Encoding.ASCII.GetBytes(header).Concat(body).ToArray(), TestContext.Current.CancellationToken);
        Assert.Equal("hello", await ReadTextAsync(framing));
    }

    [Fact]
    public async Task CountsTheLengthInBytesNotCharacters()
    {
        var (framing, input, _) = Create();
        await input.WriteAsync(Frame("{\"s\":\"héllo 😀\"}"), TestContext.Current.CancellationToken);
        Assert.Equal("{\"s\":\"héllo 😀\"}", await ReadTextAsync(framing));
    }

    [Fact]
    public async Task ReadsABodyLargerThanItsBuffer()
    {
        var (framing, input, _) = Create();
        var text = new string('x', 3 * 1024 * 1024);
        var frame = Frame(text);
        var writing = Task.Run(async () =>
        {
            for (var at = 0; at < frame.Length; at += 100_000)
            {
                await input.WriteAsync(frame.AsMemory(at, Math.Min(100_000, frame.Length - at)));
            }
        }, TestContext.Current.CancellationToken);
        Assert.Equal(text, await ReadTextAsync(framing));
        await writing;
    }

    [Fact]
    public async Task ReadsAHeaderThatOutgrowsTheFirstBuffer()
    {
        var (framing, input, _) = Create();
        await input.WriteAsync(Frame("body", "X-Padding: " + new string('p', 20_000) + "\r\n"), TestContext.Current.CancellationToken);
        Assert.Equal("body", await ReadTextAsync(framing));
    }

    [Fact]
    public async Task ReturnsNullAtACleanEnd()
    {
        var (framing, input, _) = Create();
        input.Complete();
        Assert.Null(await ReadTextAsync(framing));
    }

    [Theory]
    [InlineData("Content-Type: x\r\n\r\n")]
    [InlineData("Content-Length: abc\r\n\r\n")]
    [InlineData("Content-Length: -4\r\n\r\n")]
    [InlineData("Content-Length: \r\n\r\n")]
    [InlineData("Content-Length: 99999999999999999999\r\n\r\n")]
    [InlineData("Content-Length: 300000000\r\n\r\n")]
    [InlineData("no colon here\r\n\r\n")]
    public async Task RejectsABadHeader(string header)
    {
        var (framing, input, _) = Create();
        await input.WriteAsync(Encoding.ASCII.GetBytes(header), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() => framing.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Wire.Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RejectsAHeaderThatNeverEnds()
    {
        var (framing, input, _) = Create();
        await input.WriteAsync(Encoding.ASCII.GetBytes("Content-Length: 5\r\nX: " + new string('x', MessageFraming.MaxHeaderBytes)), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() => framing.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Wire.Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FailsWhenTheInputEndsInsideAHeader()
    {
        var (framing, input, _) = Create();
        await input.WriteAsync(Encoding.ASCII.GetBytes("Content-Len"), TestContext.Current.CancellationToken);
        input.Complete();
        await Assert.ThrowsAsync<EndOfStreamException>(() => framing.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Wire.Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FailsWhenTheInputEndsInsideABody()
    {
        var (framing, input, _) = Create();
        await input.WriteAsync(Encoding.ASCII.GetBytes("Content-Length: 10\r\n\r\nabc"), TestContext.Current.CancellationToken);
        input.Complete();
        await Assert.ThrowsAsync<EndOfStreamException>(() => framing.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Wire.Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ACancelledReadStopsWaiting()
    {
        var (framing, _, _) = Create();
        using var source = new CancellationTokenSource();
        var read = framing.ReadAsync(source.Token).AsTask();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WritesTheHeaderThenTheBody()
    {
        var (framing, _, output) = Create();
        await framing.WriteAsync("héllo"u8.ToArray(), TestContext.Current.CancellationToken);
        output.Complete();
        var written = new MemoryStream();
        await output.CopyToAsync(written, TestContext.Current.CancellationToken);
        Assert.Equal("Content-Length: 6\r\n\r\nhéllo", Encoding.UTF8.GetString(written.ToArray()));
    }

    [Fact]
    public async Task ConcurrentWritesNeverInterleave()
    {
        var (writer, _, output) = Create();
        var reader = new MessageFraming(output, new PipeStream());
        var texts = Enumerable.Range(0, 40).Select(i => new string((char)('a' + i % 26), 5000 + i)).ToList();
        await Task.WhenAll(texts.Select(text => Task.Run(() => writer.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask())));
        output.Complete();
        var received = new List<string>();
        while (await ReadTextAsync(reader) is { } text)
        {
            received.Add(text);
        }
        Assert.Equal(texts.Order(), received.Order());
    }

    [Fact]
    public async Task ACancelledWriteDoesNotStart()
    {
        var (framing, _, output) = Create();
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => framing.WriteAsync("x"u8.ToArray(), source.Token).AsTask());
        output.Complete();
        Assert.Equal(0, await output.ReadAsync(new byte[8], TestContext.Current.CancellationToken));
    }
}

using System.Text;

namespace Gaya.TextEditor.Protocol.Tests;

public sealed class ConnectionFailureTests
{
    [Fact]
    public async Task AHandlerThatThrowsOnCloseIsLoggedAndTheConnectionStillCompletes()
    {
        await using var session = new RpcSession(static connection => connection.Closed += static _ => throw new InvalidOperationException("closed handler broke"));
        session.Wire.CloseRemote();
        await session.Connection.Completion.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        Assert.Contains(session.Log, static line => line.Contains("A close handler failed"));
    }

    [Fact]
    public async Task AnAnswerThatCannotBeWrittenIsLoggedNotThrown()
    {
        await using var session = new RpcSession(static connection =>
            connection.OnRequest("test/echo", static (_, _) => Task.FromResult<object?>(1)));
        session.Wire.LocalToRemote.Complete();
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test/echo"}""");
        await Wire.WaitForLogAsync(session.Log, "was not delivered");
    }

    [Fact]
    public async Task ACancellationThatCannotBeWrittenIsLoggedNotThrown()
    {
        await using var session = new RpcSession();
        using var source = new CancellationTokenSource();
        var request = session.Connection.RequestAsync("test/slow", null, source.Token);
        await session.Wire.ReceiveAsync();
        session.Wire.LocalToRemote.Complete();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await Wire.WaitForLogAsync(session.Log, "cancellation of request");
    }

    [Fact]
    public async Task AReaderThatIgnoresCancellationIsGivenUpOnAfterAWait()
    {
        var log = new List<string>();
        var connection = new JsonRpcConnection(new StubbornStream(), new PipeStream(), log: line =>
        {
            lock (log)
            {
                log.Add(line);
            }
        });
        connection.Start();
        await connection.DisposeAsync();
        Assert.Contains(log, line => line.Contains("did not stop"));
        Assert.True(connection.Completion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ADapResponseThatCannotBeWrittenIsLoggedNotThrown()
    {
        await using var session = new DapSession(static connection =>
            connection.OnRequest("ping", static _ => Task.FromResult<object?>(null)));
        session.Wire.LocalToRemote.Complete();
        await session.Wire.SendAsync("""{"seq":1,"type":"request","command":"ping"}""");
        await Wire.WaitForLogAsync(session.Log, "was not delivered");
    }

    [Fact]
    public async Task TheBufferIsCompactedWhenAPartialHeaderFillsIt()
    {
        var input = new PipeStream();
        var framing = new MessageFraming(input, new PipeStream());
        var first = new string('a', 8158);
        var firstFrame = Encoding.ASCII.GetBytes($"Content-Length: {first.Length}\r\n\r\n{first}");
        var secondFrame = Encoding.ASCII.GetBytes("Content-Length: 5\r\n\r\nhello");
        Assert.Equal(8192, firstFrame.Length + 10);
        await input.WriteAsync(firstFrame.Concat(secondFrame.Take(10)).ToArray(), TestContext.Current.CancellationToken);
        Assert.Equal(first, Encoding.ASCII.GetString((await framing.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Wire.Patience, TestContext.Current.CancellationToken))!));
        var second = framing.ReadAsync(TestContext.Current.CancellationToken).AsTask();
        await input.WriteAsync(secondFrame.Skip(10).ToArray(), TestContext.Current.CancellationToken);
        Assert.Equal("hello", Encoding.ASCII.GetString((await second.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken))!));
    }
}

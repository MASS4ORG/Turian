namespace Gaya.TextEditor.Protocol;

/// <summary>The single reader loop of a connection: it hands each framed message to one callback in arrival order and reports
/// the end of the conversation exactly once, with the reason when the end was not clean.</summary>
sealed class MessageLoop
{
    static readonly TimeSpan StopWait = TimeSpan.FromSeconds(2);

    readonly MessageFraming framing;
    readonly Action<byte[]> onMessage;
    readonly Action<Exception?> onClosed;
    readonly Action<string>? log;
    readonly CancellationTokenSource stopping = new();
    readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task? reading;
    int closed;

    public MessageLoop(MessageFraming framing, Action<byte[]> onMessage, Action<Exception?> onClosed, Action<string>? log)
    {
        this.framing = framing;
        this.onMessage = onMessage;
        this.onClosed = onClosed;
        this.log = log;
    }

    public Task Completion => completion.Task;

    public Exception? CloseReason { get; private set; }

    public void Start()
    {
        if (reading is not null)
        {
            throw new InvalidOperationException("The connection is already started");
        }
        reading = Task.Run(ReadAsync);
    }

    /// <summary>Stops reading, waits briefly for the loop to leave, and closes the conversation if it is still open.</summary>
    public async ValueTask StopAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        if (reading is { } task)
        {
            try
            {
                await task.WaitAsync(StopWait).ConfigureAwait(false);
            }
            catch (Exception error) when (error is TimeoutException or OperationCanceledException)
            {
                log?.Invoke("The reader did not stop in time");
            }
        }
        Close(null);
    }

    async Task ReadAsync()
    {
        Exception? reason = null;
        try
        {
            while (await framing.ReadAsync(stopping.Token).ConfigureAwait(false) is { } message)
            {
                Deliver(message);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ObjectDisposedException)
        {
            reason = error;
        }
        finally
        {
            Close(reason);
        }
    }

    void Deliver(byte[] message)
    {
        try
        {
            onMessage(message);
        }
        catch (Exception error)
        {
            log?.Invoke($"A message handler failed: {error}");
        }
    }

    void Close(Exception? reason)
    {
        if (Interlocked.Exchange(ref closed, 1) != 0)
        {
            return;
        }
        CloseReason = reason;
        try
        {
            onClosed(reason);
        }
        catch (Exception error)
        {
            log?.Invoke($"A close handler failed: {error}");
        }
        completion.TrySetResult();
    }
}

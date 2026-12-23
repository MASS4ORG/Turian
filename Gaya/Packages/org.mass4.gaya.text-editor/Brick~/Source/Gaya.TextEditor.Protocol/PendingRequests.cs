namespace Gaya.TextEditor.Protocol;

/// <summary>The requests sent to a peer and not yet answered, each numbered and waiting for the answer that names it: completed by
/// that answer, failed by the peer's end (as is every request asked after it), or let go of by an asker that waits no longer.
/// Messages that wait for no answer take their numbers from the same count. Thread-safe.</summary>
sealed class PendingRequests<TAnswer>
{
    readonly Lock gate = new();
    readonly Dictionary<int, Waiting> waiting = [];
    int last;
    Func<string, Exception>? ended;

    /// <summary>Numbers a request and starts waiting for its answer; once the peer has ended, the end's failure is thrown instead.</summary>
    public (int Id, Task<TAnswer> Answer) Add(string label)
    {
        var answer = new TaskCompletionSource<TAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (ended is not null)
            {
                throw ended(label);
            }
            var id = ++last;
            waiting[id] = new Waiting(label, answer);
            return (id, answer.Task);
        }
    }

    /// <summary>The next number, for a message that waits for no answer.</summary>
    public int NextId()
    {
        lock (gate)
        {
            return ++last;
        }
    }

    /// <summary>Completes a request with its answer; false when none waits by that number.</summary>
    public bool Answer(int id, TAnswer answer) => Take(id)?.Answer.TrySetResult(answer) ?? false;

    /// <summary>Fails a request with the exception that <paramref name="failure"/> builds from its label; false when none waits.</summary>
    public bool Fail(int id, Func<string, Exception> failure) =>
        Take(id) is { } request && request.Answer.TrySetException(failure(request.Label));

    /// <summary>Lets go of a request no one waits for any longer, cancelling it; false when it was already answered.</summary>
    public bool Forget(int id, CancellationToken cancelled) => Take(id)?.Answer.TrySetCanceled(cancelled) ?? false;

    /// <summary>Ends the peer: every request waiting fails, as does each asked from now on (with the first end's failure).</summary>
    public void End(Func<string, Exception> failure)
    {
        List<Waiting> failed;
        lock (gate)
        {
            ended ??= failure;
            failed = [.. waiting.Values];
            waiting.Clear();
        }
        foreach (var request in failed)
        {
            request.Answer.TrySetException(failure(request.Label));
        }
    }

    Waiting? Take(int id)
    {
        lock (gate)
        {
            return waiting.Remove(id, out var request) ? request : null;
        }
    }

    sealed record Waiting(string Label, TaskCompletionSource<TAnswer> Answer);
}

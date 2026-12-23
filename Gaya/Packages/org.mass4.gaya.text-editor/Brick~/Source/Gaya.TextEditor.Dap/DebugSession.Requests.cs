namespace Gaya.TextEditor.Dap;

public sealed partial class DebugSession
{
    /// <summary>Asks the adapter for its threads and remembers them as <see cref="Threads"/>.</summary>
    public async Task<IReadOnlyList<DapThread>> GetThreadsAsync(CancellationToken cancellation = default)
    {
        var response = await connection.RequestAsync<DapThreadsResponse>(DapCommands.Threads, null, cancellation)
            .ConfigureAwait(false);
        lock (gate)
        {
            threads = [.. response.Threads ?? []];
        }
        return Threads;
    }

    /// <summary>Gets a page of a thread's stack, the innermost frame first.</summary>
    /// <param name="threadId">The thread.</param>
    /// <param name="start">The first frame to return.</param>
    /// <param name="levels">How many frames to return; all when null.</param>
    /// <param name="cancellation">Cancels the wait.</param>
    public Task<DapStackTraceResponse> GetStackTraceAsync(
        int threadId, int start = 0, int? levels = null, CancellationToken cancellation = default) =>
        connection.RequestAsync<DapStackTraceResponse>(
            DapCommands.StackTrace, new DapStackTraceArguments(threadId, start, levels), cancellation);

    /// <summary>Gets the scopes of a frame, such as its locals; their variables are fetched with <see cref="GetVariablesAsync"/>.</summary>
    public async Task<IReadOnlyList<DapScope>> GetScopesAsync(int frameId, CancellationToken cancellation = default) =>
        (await connection.RequestAsync<DapScopesResponse>(DapCommands.Scopes, new DapScopesArguments(frameId), cancellation)
            .ConfigureAwait(false)).Scopes ?? [];

    /// <summary>Gets the children of a scope or variable, which is how the tree of variables is read lazily one level at a time.
    /// A reference is good only until the debuggee resumes.</summary>
    public async Task<IReadOnlyList<DapVariable>> GetVariablesAsync(
        int variablesReference, CancellationToken cancellation = default) =>
        (await connection.RequestAsync<DapVariablesResponse>(
            DapCommands.Variables, new DapVariablesArguments(variablesReference), cancellation).ConfigureAwait(false))
        .Variables ?? [];

    /// <summary>Evaluates an expression in a frame, or in the global scope when <paramref name="frameId"/> is null.</summary>
    public Task<DapEvaluateResponse> EvaluateAsync(
        string expression,
        int? frameId = null,
        EvaluateContext context = EvaluateContext.Repl,
        CancellationToken cancellation = default) =>
        connection.RequestAsync<DapEvaluateResponse>(
            DapCommands.Evaluate,
            new DapEvaluateArguments(expression, frameId, context.ToString().ToLowerInvariant()),
            cancellation);

    /// <summary>Resumes the debuggee; <paramref name="threadId"/> defaults to the thread it stopped on.</summary>
    public async Task ContinueAsync(int? threadId = null, CancellationToken cancellation = default) =>
        await ResumeAsync(DapCommands.Continue, static id => new DapContinueArguments(id), threadId, cancellation).ConfigureAwait(false);

    /// <summary>Steps over the current line; <paramref name="threadId"/> defaults to the thread it stopped on.</summary>
    public async Task NextAsync(int? threadId = null, CancellationToken cancellation = default) =>
        await ResumeAsync(DapCommands.Next, static id => new DapStepArguments(id), threadId, cancellation).ConfigureAwait(false);

    /// <summary>Steps into the current line; <paramref name="threadId"/> defaults to the thread it stopped on.</summary>
    public async Task StepInAsync(int? threadId = null, CancellationToken cancellation = default) =>
        await ResumeAsync(DapCommands.StepIn, static id => new DapStepInArguments(id), threadId, cancellation).ConfigureAwait(false);

    /// <summary>Steps out of the current method; <paramref name="threadId"/> defaults to the thread it stopped on.</summary>
    public async Task StepOutAsync(int? threadId = null, CancellationToken cancellation = default) =>
        await ResumeAsync(DapCommands.StepOut, static id => new DapStepArguments(id), threadId, cancellation).ConfigureAwait(false);

    /// <summary>Asks the running debuggee to stop; the session stays running until the adapter reports the stop.</summary>
    public async Task PauseAsync(int? threadId = null, CancellationToken cancellation = default)
    {
        var id = await ResolveThreadAsync(threadId, cancellation).ConfigureAwait(false);
        await connection.RequestAsync(DapCommands.Pause, new DapPauseArguments(id), cancellation).ConfigureAwait(false);
    }

    /// <summary>Marks the session running before the request goes out, because the adapter's next event may overtake its answer,
    /// and takes the mark back when the request fails.</summary>
    async Task ResumeAsync(string command, Func<int, object> arguments, int? threadId, CancellationToken cancellation)
    {
        await FlushAsync(cancellation).ConfigureAwait(false);
        var id = await ResolveThreadAsync(threadId, cancellation).ConfigureAwait(false);
        var resumed = Transition(DebugSessionState.Running, static from => from == DebugSessionState.Stopped);
        try
        {
            await connection.RequestAsync(command, arguments(id), cancellation).ConfigureAwait(false);
        }
        catch
        {
            if (resumed)
            {
                Transition(DebugSessionState.Stopped, static from => from == DebugSessionState.Running);
            }
            throw;
        }
    }

    async Task<int> ResolveThreadAsync(int? threadId, CancellationToken cancellation)
    {
        lock (gate)
        {
            if ((threadId ?? stoppedThreadId ?? threads.FirstOrDefault()?.Id) is { } known)
            {
                return known;
            }
        }
        var refreshed = await GetThreadsAsync(cancellation).ConfigureAwait(false);
        return refreshed.Count > 0
            ? refreshed[0].Id
            : throw new InvalidOperationException("The debuggee has no thread to act on");
    }
}

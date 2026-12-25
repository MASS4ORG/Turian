namespace Gaya.TextEditor.Dap;

public sealed partial class DebugSession
{
    void OnInitialized()
    {
        Transition(DebugSessionState.Configuring, static from => from == DebugSessionState.Initializing);
        initialized.TrySetResult();
    }

    void OnStopped(DapStoppedEvent stop)
    {
        lock (gate)
        {
            if (state == DebugSessionState.Terminated)
            {
                return;
            }
            stoppedThreadId = stop.ThreadId ?? threads.FirstOrDefault()?.Id;
            stopReason = stop.Reason;
            stopDescription = stop.Description ?? stop.Text;
        }
        Transition(DebugSessionState.Stopped, static from => from != DebugSessionState.Terminated);
        Raise(Stopped, stop);
    }

    void OnContinued(DapContinuedEvent resumed)
    {
        bool everything;
        lock (gate)
        {
            everything = resumed.AllThreadsContinued != false || resumed.ThreadId == stoppedThreadId;
        }
        if (everything)
        {
            Transition(DebugSessionState.Running, static from => from == DebugSessionState.Stopped);
        }
        Raise(Continued, resumed);
    }

    void OnExited(DapExitedEvent exit)
    {
        lock (gate)
        {
            exitCode = exit.ExitCode;
        }
        Raise(Exited, exit.ExitCode);
    }

    void OnOutput(DapOutputEvent output) =>
        Raise(Output, new DebugOutput(output.Category ?? "console", output.Output, output.Source, output.Line));

    void OnThread(DapThreadEvent change)
    {
        lock (gate)
        {
            if (change.Reason == "exited")
            {
                threads.RemoveAll(thread => thread.Id == change.ThreadId);
            }
            else if (threads.All(thread => thread.Id != change.ThreadId))
            {
                threads.Add(new DapThread(change.ThreadId, $"Thread {change.ThreadId}"));
            }
        }
    }

    async Task<object?> RunInTerminalAsync(DapRunInTerminalArguments request)
    {
        if (options.RunInTerminal is not { } run)
        {
            throw new NotSupportedException("This client cannot run a program in a terminal");
        }
        return await run(request, lifetime.Token).ConfigureAwait(false);
    }
}

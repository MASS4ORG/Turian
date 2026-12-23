namespace Gaya.TextEditor.Dap.Tests;

/// <summary>A debug session wired to a fake adapter, with everything it raises recorded.</summary>
public sealed class Rig : IAsyncDisposable
{
    readonly Lock gate = new();
    readonly List<DebugSessionState> states = [];
    readonly List<DapStoppedEvent> stops = [];
    readonly List<DebugOutput> outputs = [];
    readonly List<int> exits = [];
    readonly List<string?> terminations = [];
    readonly List<IReadOnlyList<string>> breakpointChanges = [];
    readonly List<string> log = [];

    public Rig(FakeAdapter? adapter = null, DebugSessionOptions? options = null, ExceptionFilterSelection? filters = null)
    {
        Adapter = adapter ?? FakeAdapter.Create();
        Session = new DebugSession(
            Adapter,
            options ?? new DebugSessionOptions
            {
                AdapterId = "fake",
                Configuration = new JsonObject { ["program"] = "app.dll" },
            },
            Breakpoints,
            filters,
            line =>
            {
                lock (gate)
                {
                    log.Add(line);
                }
            });
        Session.StateChanged += state => Add(states, state);
        Session.Stopped += stop => Add(stops, stop);
        Session.Output += output => Add(outputs, output);
        Session.Exited += code => Add(exits, code);
        Session.Terminated += reason => Add(terminations, reason);
        Session.BreakpointsChanged += paths => Add(breakpointChanges, paths);
    }

    public FakeAdapter Adapter { get; }

    public BreakpointStore Breakpoints { get; } = new();

    public DebugSession Session { get; }

    public IReadOnlyList<DebugSessionState> States => Copy(states);

    public IReadOnlyList<DapStoppedEvent> Stops => Copy(stops);

    public IReadOnlyList<DebugOutput> Outputs => Copy(outputs);

    public IReadOnlyList<int> Exits => Copy(exits);

    public IReadOnlyList<string?> Terminations => Copy(terminations);

    public IReadOnlyList<IReadOnlyList<string>> BreakpointChanges => Copy(breakpointChanges);

    public IReadOnlyList<string> Log => Copy(log);

    public static string Full(string relative) => Path.GetFullPath(relative);

    public async Task StartAsync() => await Session.StartAsync().WaitAsync(FakeAdapter.Patience);

    /// <summary>Starts the session and stops the debuggee, as a breakpoint does.</summary>
    public async Task StartAndStopAsync()
    {
        await StartAsync();
        await StopOnAsync("breakpoint");
    }

    public async Task StopOnAsync(string reason, int threadId = 1)
    {
        var before = Stops.Count;
        await Adapter.SendEventAsync("stopped", $$"""{"reason":"{{reason}}","threadId":{{threadId}}}""");
        await Until(() => Stops.Count > before);
    }

    public static async Task Until(Func<bool> condition, string? what = null)
    {
        var deadline = DateTime.UtcNow + FakeAdapter.Patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Never happened: {what ?? "the awaited condition"}");
            await Task.Delay(5);
        }
    }

    public async ValueTask DisposeAsync() => await Session.DisposeAsync();

    void Add<T>(List<T> list, T item)
    {
        lock (gate)
        {
            list.Add(item);
        }
    }

    IReadOnlyList<T> Copy<T>(List<T> list)
    {
        lock (gate)
        {
            return [.. list];
        }
    }
}

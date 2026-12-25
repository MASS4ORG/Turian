namespace Gaya.TextEditor.Dap;

/// <summary>Where a debug session is in its life; it only moves forward through the setup and then between running and stopped
/// until it ends.</summary>
public enum DebugSessionState
{
    /// <summary>The adapter is being told about the client and asked to start or attach.</summary>
    Initializing,

    /// <summary>The adapter is ready for breakpoints and the client is sending its configuration.</summary>
    Configuring,

    /// <summary>The debuggee runs.</summary>
    Running,

    /// <summary>The debuggee is stopped and its state can be inspected.</summary>
    Stopped,

    /// <summary>The session is over: the debuggee ended, the client stopped it, or the adapter failed.</summary>
    Terminated,
}

/// <summary>How the adapter gets its debuggee.</summary>
public enum DebugStartKind
{
    /// <summary>The adapter starts the program.</summary>
    Launch,

    /// <summary>The adapter attaches to a program that already runs.</summary>
    Attach,
}

/// <summary>Where an expression to evaluate comes from, which decides how much side effect the adapter allows.</summary>
public enum EvaluateContext
{
    /// <summary>Typed in the debug console.</summary>
    Repl,

    /// <summary>A watch expression.</summary>
    Watch,

    /// <summary>The text under the mouse in the editor.</summary>
    Hover,
}

/// <summary>Text the debuggee or adapter wrote.</summary>
/// <param name="Category">Either <c>console</c>, <c>important</c>, <c>stdout</c>, <c>stderr</c> or <c>telemetry</c>.</param>
/// <param name="Text">The text, with its line ends.</param>
/// <param name="Source">The source it comes from, when the adapter says.</param>
/// <param name="Line">The line it comes from, when the adapter says.</param>
public sealed record DebugOutput(string Category, string Text, DapSource? Source = null, int? Line = null);

/// <summary>Runs the program of a <c>runInTerminal</c> request, which the adapter makes when it wants a terminal for the debuggee.</summary>
/// <param name="arguments">The program, its arguments, folder and environment.</param>
/// <param name="cancellation">Cancelled when the session is disposed.</param>
public delegate Task<DapRunInTerminalResponse> RunInTerminalHandler(
    DapRunInTerminalArguments arguments, CancellationToken cancellation);

/// <summary>What a debug session needs besides its adapter.</summary>
public sealed class DebugSessionOptions
{
    /// <summary>The id of the adapter, as the adapter's own documentation names it.</summary>
    public required string AdapterId { get; init; }

    /// <summary>Whether to launch the program or attach to it.</summary>
    public DebugStartKind Start { get; init; } = DebugStartKind.Launch;

    /// <summary>The free-form arguments of <c>launch</c> or <c>attach</c>, which only the adapter knows how to read.</summary>
    public JsonObject Configuration { get; init; } = new();

    /// <summary>Runs the debuggee in a terminal when the adapter asks; when null the session says it cannot and the
    /// adapter falls back to its own console.</summary>
    public RunInTerminalHandler? RunInTerminal { get; init; }

    /// <summary>How long <see cref="DebugSession.StopAsync"/> waits for each polite step before it goes on to the next and,
    /// last, kills the adapter.</summary>
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The name the client gives the adapter.</summary>
    public string ClientName { get; init; } = "Gaya";
}

namespace Gaya.TextEditor.Protocol;

/// <summary>The arguments of <c>initialize</c>, which tells the adapter about the client.</summary>
/// <param name="AdapterId">The id of the adapter the client wants.</param>
/// <param name="ClientId">The client's id.</param>
/// <param name="ClientName">The client's name.</param>
/// <param name="Locale">The language of messages.</param>
/// <param name="LinesStartAt1">Whether lines count from one.</param>
/// <param name="ColumnsStartAt1">Whether columns count from one.</param>
/// <param name="PathFormat">Either <c>path</c> or <c>uri</c>.</param>
/// <param name="SupportsVariableType">Whether the client shows variable types.</param>
/// <param name="SupportsVariablePaging">Whether the client pages variables.</param>
/// <param name="SupportsRunInTerminalRequest">Whether the client runs <c>runInTerminal</c>.</param>
/// <param name="SupportsStartDebuggingRequest">Whether the client runs <c>startDebugging</c>.</param>
/// <param name="SupportsProgressReporting">Whether the client shows progress events.</param>
public sealed record DapInitializeArguments(
    [property: JsonPropertyName("adapterID")] string AdapterId,
    [property: JsonPropertyName("clientID")] string? ClientId = null,
    string? ClientName = null,
    string? Locale = null,
    bool LinesStartAt1 = true,
    bool ColumnsStartAt1 = true,
    string PathFormat = "path",
    bool SupportsVariableType = true,
    bool SupportsVariablePaging = false,
    bool SupportsRunInTerminalRequest = false,
    bool SupportsStartDebuggingRequest = false,
    bool SupportsProgressReporting = false);

/// <summary>The arguments of <c>setBreakpoints</c>, which replaces all the breakpoints of one source.</summary>
/// <param name="Source">The source.</param>
/// <param name="Breakpoints">The breakpoints it should have.</param>
/// <param name="SourceModified">Whether the source changed since it was built.</param>
public sealed record DapSetBreakpointsArguments(DapSource Source, List<DapSourceBreakpoint>? Breakpoints = null, bool? SourceModified = null);

/// <summary>The answer to <c>setBreakpoints</c>.</summary>
/// <param name="Breakpoints">One per requested breakpoint, in order.</param>
public sealed record DapSetBreakpointsResponse(List<DapBreakpoint> Breakpoints);

/// <summary>The arguments of <c>setExceptionBreakpoints</c>.</summary>
/// <param name="Filters">The identifiers of the filters that are on.</param>
/// <param name="FilterOptions">Filters with conditions.</param>
public sealed record DapSetExceptionBreakpointsArguments(List<string> Filters, List<DapExceptionFilterOptions>? FilterOptions = null);

/// <summary>The answer to <c>threads</c>.</summary>
/// <param name="Threads">The threads.</param>
public sealed record DapThreadsResponse(List<DapThread> Threads);

/// <summary>The arguments of <c>stackTrace</c>.</summary>
/// <param name="ThreadId">The thread.</param>
/// <param name="StartFrame">The first frame to return.</param>
/// <param name="Levels">How many frames to return; all when null.</param>
public sealed record DapStackTraceArguments(int ThreadId, int? StartFrame = null, int? Levels = null);

/// <summary>The answer to <c>stackTrace</c>.</summary>
/// <param name="StackFrames">The frames, the innermost first.</param>
/// <param name="TotalFrames">How many frames the thread has.</param>
public sealed record DapStackTraceResponse(List<DapStackFrame> StackFrames, int? TotalFrames = null);

/// <summary>The arguments of <c>scopes</c>.</summary>
/// <param name="FrameId">The frame.</param>
public sealed record DapScopesArguments(int FrameId);

/// <summary>The answer to <c>scopes</c>.</summary>
/// <param name="Scopes">The frame's scopes.</param>
public sealed record DapScopesResponse(List<DapScope> Scopes);

/// <summary>The arguments of <c>variables</c>.</summary>
/// <param name="VariablesReference">The scope or variable to list.</param>
/// <param name="Filter">Either <c>indexed</c> or <c>named</c>, to list only those.</param>
/// <param name="Start">The first child to return.</param>
/// <param name="Count">How many children to return.</param>
public sealed record DapVariablesArguments(int VariablesReference, string? Filter = null, int? Start = null, int? Count = null);

/// <summary>The answer to <c>variables</c>.</summary>
/// <param name="Variables">The children.</param>
public sealed record DapVariablesResponse(List<DapVariable> Variables);

/// <summary>The arguments of <c>evaluate</c>.</summary>
/// <param name="Expression">The expression.</param>
/// <param name="FrameId">The frame to evaluate it in; the global scope when null.</param>
/// <param name="Context">Where it comes from: <c>watch</c>, <c>repl</c>, <c>hover</c> or <c>clipboard</c>.</param>
public sealed record DapEvaluateArguments(string Expression, int? FrameId = null, string? Context = null);

/// <summary>The answer to <c>evaluate</c>.</summary>
/// <param name="Result">The value as text.</param>
/// <param name="Type">The type.</param>
/// <param name="VariablesReference">A number to ask for the children by, or zero.</param>
/// <param name="NamedVariables">How many named children it has.</param>
/// <param name="IndexedVariables">How many indexed children it has.</param>
/// <param name="MemoryReference">A reference to the memory it holds.</param>
public sealed record DapEvaluateResponse(string Result, string? Type = null, int VariablesReference = 0, int? NamedVariables = null, int? IndexedVariables = null, string? MemoryReference = null);

/// <summary>The arguments of <c>continue</c>.</summary>
/// <param name="ThreadId">The thread to resume.</param>
/// <param name="SingleThread">Whether to resume only that thread.</param>
public sealed record DapContinueArguments(int ThreadId, bool? SingleThread = null);

/// <summary>The answer to <c>continue</c>.</summary>
/// <param name="AllThreadsContinued">Whether every thread was resumed; true when absent.</param>
public sealed record DapContinueResponse(bool? AllThreadsContinued = null);

/// <summary>The arguments of <c>next</c> and <c>stepOut</c>.</summary>
/// <param name="ThreadId">The thread to step.</param>
/// <param name="SingleThread">Whether to resume only that thread.</param>
/// <param name="Granularity">How far to step: <c>statement</c>, <c>line</c> or <c>instruction</c>.</param>
public sealed record DapStepArguments(int ThreadId, bool? SingleThread = null, string? Granularity = null);

/// <summary>The arguments of <c>stepIn</c>.</summary>
/// <param name="ThreadId">The thread to step.</param>
/// <param name="SingleThread">Whether to resume only that thread.</param>
/// <param name="TargetId">Which call to step into, when the adapter offered a choice.</param>
/// <param name="Granularity">How far to step.</param>
public sealed record DapStepInArguments(int ThreadId, bool? SingleThread = null, int? TargetId = null, string? Granularity = null);

/// <summary>The arguments of <c>pause</c>.</summary>
/// <param name="ThreadId">The thread to pause.</param>
public sealed record DapPauseArguments(int ThreadId);

/// <summary>The arguments of <c>disconnect</c>.</summary>
/// <param name="Restart">Whether the client will reconnect.</param>
/// <param name="TerminateDebuggee">Whether to end the debuggee; the adapter decides when null.</param>
/// <param name="SuspendDebuggee">Whether to leave the debuggee stopped.</param>
public sealed record DapDisconnectArguments(bool? Restart = null, bool? TerminateDebuggee = null, bool? SuspendDebuggee = null);

/// <summary>The arguments of <c>terminate</c>.</summary>
/// <param name="Restart">Whether the client will restart.</param>
public sealed record DapTerminateArguments(bool? Restart = null);

/// <summary>The adapter's request that the client run a program in a terminal (<c>runInTerminal</c>).</summary>
/// <param name="Args">The program and its arguments.</param>
/// <param name="Cwd">The working folder.</param>
/// <param name="Kind">Either <c>integrated</c> or <c>external</c>.</param>
/// <param name="Title">The terminal's title.</param>
/// <param name="Env">The environment to add; a null value removes the variable.</param>
/// <param name="ArgsCanBeInterpretedByShell">Whether the shell may interpret the arguments.</param>
public sealed record DapRunInTerminalArguments(List<string> Args, string Cwd, string? Kind = null, string? Title = null, Dictionary<string, string?>? Env = null, bool? ArgsCanBeInterpretedByShell = null);

/// <summary>The client's answer to <c>runInTerminal</c>.</summary>
/// <param name="ProcessId">The id of the process it started.</param>
/// <param name="ShellProcessId">The id of the shell that runs it.</param>
public sealed record DapRunInTerminalResponse(int? ProcessId = null, int? ShellProcessId = null);

/// <summary>The adapter's request that the client start another debug session (<c>startDebugging</c>).</summary>
/// <param name="Configuration">The configuration of the new session, free-form.</param>
/// <param name="Request">Either <c>launch</c> or <c>attach</c>.</param>
public sealed record DapStartDebuggingArguments(JsonObject Configuration, string Request);

/// <summary>The body of the <c>stopped</c> event: the debuggee stopped.</summary>
/// <param name="Reason">Why: <c>step</c>, <c>breakpoint</c>, <c>exception</c>, <c>pause</c>, <c>entry</c> and so on.</param>
/// <param name="Description">A description to show.</param>
/// <param name="ThreadId">The thread that stopped.</param>
/// <param name="PreserveFocusHint">Whether the client should leave its focus where it is.</param>
/// <param name="Text">More about why.</param>
/// <param name="AllThreadsStopped">Whether every thread stopped.</param>
/// <param name="HitBreakpointIds">The breakpoints that were hit.</param>
public sealed record DapStoppedEvent(string Reason, string? Description = null, int? ThreadId = null, bool? PreserveFocusHint = null, string? Text = null, bool? AllThreadsStopped = null, List<int>? HitBreakpointIds = null);

/// <summary>The body of the <c>continued</c> event.</summary>
/// <param name="ThreadId">The thread that resumed.</param>
/// <param name="AllThreadsContinued">Whether every thread resumed.</param>
public sealed record DapContinuedEvent(int ThreadId, bool? AllThreadsContinued = null);

/// <summary>The body of the <c>exited</c> event: the debuggee ended.</summary>
/// <param name="ExitCode">Its exit code.</param>
public sealed record DapExitedEvent(int ExitCode);

/// <summary>The body of the <c>terminated</c> event: the session ended.</summary>
/// <param name="Restart">Data to restart with, as the adapter sent it.</param>
public sealed record DapTerminatedEvent(JsonElement? Restart = null);

/// <summary>The body of the <c>output</c> event.</summary>
/// <param name="Output">The text.</param>
/// <param name="Category">Either <c>console</c>, <c>important</c>, <c>stdout</c>, <c>stderr</c> or <c>telemetry</c>.</param>
/// <param name="Group">Starts or ends a group: <c>start</c>, <c>startCollapsed</c> or <c>end</c>.</param>
/// <param name="VariablesReference">A number to ask for structured output by.</param>
/// <param name="Source">The source the output comes from.</param>
/// <param name="Line">The line it comes from.</param>
/// <param name="Column">The column it comes from.</param>
/// <param name="Data">Free-form data.</param>
public sealed record DapOutputEvent(string Output, string? Category = null, string? Group = null, int? VariablesReference = null, DapSource? Source = null, int? Line = null, int? Column = null, JsonElement? Data = null);

/// <summary>The body of the <c>breakpoint</c> event: a breakpoint changed.</summary>
/// <param name="Reason">Either <c>changed</c>, <c>new</c> or <c>removed</c>.</param>
/// <param name="Breakpoint">The breakpoint.</param>
public sealed record DapBreakpointEvent(string Reason, DapBreakpoint Breakpoint);

/// <summary>The body of the <c>thread</c> event.</summary>
/// <param name="Reason">Either <c>started</c> or <c>exited</c>.</param>
/// <param name="ThreadId">The thread.</param>
public sealed record DapThreadEvent(string Reason, int ThreadId);

/// <summary>The body of the <c>module</c> event.</summary>
/// <param name="Reason">Either <c>new</c>, <c>changed</c> or <c>removed</c>.</param>
/// <param name="Module">The module.</param>
public sealed record DapModuleEvent(string Reason, DapModule Module);

/// <summary>The body of the <c>process</c> event: the debuggee's process.</summary>
/// <param name="Name">The process's name.</param>
/// <param name="SystemProcessId">Its operating system id.</param>
/// <param name="IsLocalProcess">Whether it runs on the same machine as the client.</param>
/// <param name="StartMethod">How it started: <c>launch</c>, <c>attach</c> or <c>attachForSuspendedLaunch</c>.</param>
/// <param name="PointerSize">Its pointer size in bits.</param>
public sealed record DapProcessEvent(string Name, int? SystemProcessId = null, bool? IsLocalProcess = null, string? StartMethod = null, int? PointerSize = null);

/// <summary>The names of the Debug Adapter Protocol commands the client sends or serves, each written once.</summary>
public static class DapCommands
{
    /// <summary>Tells the adapter about the client and gets its capabilities.</summary>
    public const string Initialize = "initialize";

    /// <summary>Starts the debuggee.</summary>
    public const string Launch = "launch";

    /// <summary>Attaches to a running process.</summary>
    public const string Attach = "attach";

    /// <summary>Ends the setup phase.</summary>
    public const string ConfigurationDone = "configurationDone";

    /// <summary>Sets the breakpoints of a source.</summary>
    public const string SetBreakpoints = "setBreakpoints";

    /// <summary>Sets the exception filters.</summary>
    public const string SetExceptionBreakpoints = "setExceptionBreakpoints";

    /// <summary>Lists the threads.</summary>
    public const string Threads = "threads";

    /// <summary>Gets a thread's stack.</summary>
    public const string StackTrace = "stackTrace";

    /// <summary>Gets a frame's scopes.</summary>
    public const string Scopes = "scopes";

    /// <summary>Gets the variables of a scope or variable.</summary>
    public const string Variables = "variables";

    /// <summary>Evaluates an expression.</summary>
    public const string Evaluate = "evaluate";

    /// <summary>Resumes execution.</summary>
    public const string Continue = "continue";

    /// <summary>Steps over.</summary>
    public const string Next = "next";

    /// <summary>Steps in.</summary>
    public const string StepIn = "stepIn";

    /// <summary>Steps out.</summary>
    public const string StepOut = "stepOut";

    /// <summary>Pauses a thread.</summary>
    public const string Pause = "pause";

    /// <summary>Ends the session.</summary>
    public const string Disconnect = "disconnect";

    /// <summary>Asks the debuggee to end.</summary>
    public const string Terminate = "terminate";

    /// <summary>The adapter asks the client to run a program in a terminal.</summary>
    public const string RunInTerminal = "runInTerminal";

    /// <summary>The adapter asks the client to start another session.</summary>
    public const string StartDebugging = "startDebugging";
}

/// <summary>The names of the Debug Adapter Protocol events, each written once.</summary>
public static class DapEventNames
{
    /// <summary>The adapter is ready for breakpoints.</summary>
    public const string Initialized = "initialized";

    /// <summary>The debuggee stopped.</summary>
    public const string Stopped = "stopped";

    /// <summary>The debuggee resumed.</summary>
    public const string Continued = "continued";

    /// <summary>The debuggee ended.</summary>
    public const string Exited = "exited";

    /// <summary>The session ended.</summary>
    public const string Terminated = "terminated";

    /// <summary>The debuggee or adapter wrote output.</summary>
    public const string Output = "output";

    /// <summary>A breakpoint changed.</summary>
    public const string Breakpoint = "breakpoint";

    /// <summary>A thread started or ended.</summary>
    public const string Thread = "thread";

    /// <summary>A module loaded, changed or unloaded.</summary>
    public const string Module = "module";

    /// <summary>The debuggee's process is known.</summary>
    public const string Process = "process";
}

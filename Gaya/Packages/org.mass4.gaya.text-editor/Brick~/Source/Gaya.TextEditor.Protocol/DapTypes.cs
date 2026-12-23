namespace Gaya.TextEditor.Protocol;

/// <summary>A source file, or generated source, as the adapter names it.</summary>
/// <param name="Name">The name to show.</param>
/// <param name="Path">The path on the machine the adapter runs on.</param>
/// <param name="SourceReference">A number to ask the adapter for the content by, when there is no path.</param>
/// <param name="PresentationHint">How to present it: <c>normal</c>, <c>emphasize</c> or <c>deemphasize</c>.</param>
/// <param name="Origin">Where it came from, such as <c>internal module</c>.</param>
public sealed record DapSource(string? Name = null, string? Path = null, int? SourceReference = null, string? PresentationHint = null, string? Origin = null);

/// <summary>A breakpoint the client asks for in a source.</summary>
/// <param name="Line">The line, one-based unless the client said otherwise.</param>
/// <param name="Column">The column.</param>
/// <param name="Condition">An expression that must be true to stop.</param>
/// <param name="HitCondition">An expression on the hit count that must be true to stop.</param>
/// <param name="LogMessage">A message to log instead of stopping, making it a logpoint.</param>
public sealed record DapSourceBreakpoint(int Line, int? Column = null, string? Condition = null, string? HitCondition = null, string? LogMessage = null);

/// <summary>A breakpoint as the adapter set it.</summary>
/// <param name="Id">The adapter's id for it.</param>
/// <param name="Verified">Whether it could be set; false while it is pending or rejected.</param>
/// <param name="Message">Why it was not verified.</param>
/// <param name="Source">The source it sits in.</param>
/// <param name="Line">The line it actually sits at.</param>
/// <param name="Column">The column it actually sits at.</param>
/// <param name="EndLine">The line it ends at.</param>
/// <param name="EndColumn">The column it ends at.</param>
public sealed record DapBreakpoint(int? Id, bool Verified, string? Message = null, DapSource? Source = null, int? Line = null, int? Column = null, int? EndLine = null, int? EndColumn = null);

/// <summary>A kind of exception the adapter can stop on.</summary>
/// <param name="Filter">The identifier to ask for it by.</param>
/// <param name="Label">The name to show.</param>
/// <param name="Default">Whether it is on unless the user chooses otherwise.</param>
/// <param name="SupportsCondition">Whether it takes a condition.</param>
/// <param name="ConditionDescription">What the condition means.</param>
/// <param name="Description">What the filter stops on.</param>
public sealed record DapExceptionBreakpointsFilter(string Filter, string Label, bool? Default = null, bool? SupportsCondition = null, string? ConditionDescription = null, string? Description = null);

/// <summary>An exception filter with its condition.</summary>
/// <param name="FilterId">The filter's identifier.</param>
/// <param name="Condition">The condition, when it takes one.</param>
public sealed record DapExceptionFilterOptions(string FilterId, string? Condition = null);

/// <summary>What the adapter can do, as it answers <c>initialize</c>; a feature that is absent or false is not supported.</summary>
public sealed class DapCapabilities
{
    /// <summary>Whether <c>configurationDone</c> is supported.</summary>
    public bool? SupportsConfigurationDoneRequest { get; init; }

    /// <summary>Whether function breakpoints are supported.</summary>
    public bool? SupportsFunctionBreakpoints { get; init; }

    /// <summary>Whether breakpoint conditions are supported.</summary>
    public bool? SupportsConditionalBreakpoints { get; init; }

    /// <summary>Whether hit conditions are supported.</summary>
    public bool? SupportsHitConditionalBreakpoints { get; init; }

    /// <summary>Whether evaluating on hover is supported.</summary>
    public bool? SupportsEvaluateForHovers { get; init; }

    /// <summary>The exception filters the adapter offers.</summary>
    public List<DapExceptionBreakpointsFilter>? ExceptionBreakpointFilters { get; init; }

    /// <summary>Whether stepping back is supported.</summary>
    public bool? SupportsStepBack { get; init; }

    /// <summary>Whether variables can be set.</summary>
    public bool? SupportsSetVariable { get; init; }

    /// <summary>Whether a frame can be restarted.</summary>
    public bool? SupportsRestartFrame { get; init; }

    /// <summary>Whether completions in the debug console are supported.</summary>
    public bool? SupportsCompletionsRequest { get; init; }

    /// <summary>Whether the modules request is supported.</summary>
    public bool? SupportsModulesRequest { get; init; }

    /// <summary>Whether a session can be restarted.</summary>
    public bool? SupportsRestartRequest { get; init; }

    /// <summary>Whether exception options are supported.</summary>
    public bool? SupportsExceptionOptions { get; init; }

    /// <summary>Whether exception details can be asked for.</summary>
    public bool? SupportsExceptionInfoRequest { get; init; }

    /// <summary>Whether exception filters take options.</summary>
    public bool? SupportsExceptionFilterOptions { get; init; }

    /// <summary>Whether <c>disconnect</c> can say to end the debuggee.</summary>
    public bool? SupportTerminateDebuggee { get; init; }

    /// <summary>Whether stack traces can be loaded in pages.</summary>
    public bool? SupportsDelayedStackTraceLoading { get; init; }

    /// <summary>Whether logpoints are supported.</summary>
    public bool? SupportsLogPoints { get; init; }

    /// <summary>Whether <c>terminate</c> is supported.</summary>
    public bool? SupportsTerminateRequest { get; init; }

    /// <summary>Whether <c>cancel</c> is supported.</summary>
    public bool? SupportsCancelRequest { get; init; }

    /// <summary>Whether value formatting options are supported.</summary>
    public bool? SupportsValueFormattingOptions { get; init; }
}

/// <summary>A thread of the debuggee.</summary>
/// <param name="Id">The thread's id.</param>
/// <param name="Name">The thread's name.</param>
public sealed record DapThread(int Id, string Name);

/// <summary>A frame of a thread's stack.</summary>
/// <param name="Id">The frame's id, to ask for its scopes by.</param>
/// <param name="Name">The name to show, usually the method.</param>
/// <param name="Source">The source it is in.</param>
/// <param name="Line">The line it is at.</param>
/// <param name="Column">The column it is at.</param>
/// <param name="EndLine">The line it ends at.</param>
/// <param name="EndColumn">The column it ends at.</param>
/// <param name="PresentationHint">How to present it: <c>normal</c>, <c>label</c> or <c>subtle</c>.</param>
public sealed record DapStackFrame(int Id, string Name, DapSource? Source, int Line, int Column, int? EndLine = null, int? EndColumn = null, string? PresentationHint = null);

/// <summary>A group of variables of a frame, such as its locals.</summary>
/// <param name="Name">The name to show.</param>
/// <param name="VariablesReference">The number to ask for its variables by.</param>
/// <param name="Expensive">Whether fetching it is slow, so it should be fetched on demand.</param>
/// <param name="NamedVariables">How many named variables it has.</param>
/// <param name="IndexedVariables">How many indexed variables it has.</param>
public sealed record DapScope(string Name, int VariablesReference, bool Expensive = false, int? NamedVariables = null, int? IndexedVariables = null);

/// <summary>How to present a variable.</summary>
/// <param name="Kind">What it is: <c>property</c>, <c>method</c>, <c>class</c>, <c>data</c> and so on.</param>
/// <param name="Attributes">Its attributes, such as <c>readOnly</c>.</param>
/// <param name="Visibility">Whether it is <c>public</c>, <c>private</c> or <c>protected</c>.</param>
public sealed record DapVariablePresentationHint(string? Kind = null, List<string>? Attributes = null, string? Visibility = null);

/// <summary>A variable, or an element or member of one.</summary>
/// <param name="Name">The name to show.</param>
/// <param name="Value">The value as text.</param>
/// <param name="Type">The type.</param>
/// <param name="VariablesReference">A number to ask for its children by, or zero when it has none.</param>
/// <param name="NamedVariables">How many named children it has.</param>
/// <param name="IndexedVariables">How many indexed children it has.</param>
/// <param name="EvaluateName">An expression that evaluates to it.</param>
/// <param name="PresentationHint">How to present it.</param>
/// <param name="MemoryReference">A reference to the memory it holds.</param>
public sealed record DapVariable(
    string Name,
    string Value,
    string? Type = null,
    int VariablesReference = 0,
    int? NamedVariables = null,
    int? IndexedVariables = null,
    string? EvaluateName = null,
    DapVariablePresentationHint? PresentationHint = null,
    string? MemoryReference = null);

/// <summary>A module the debuggee loaded.</summary>
/// <param name="Id">The module's id, a number or a string.</param>
/// <param name="Name">The module's name.</param>
/// <param name="Path">Where it was loaded from.</param>
/// <param name="IsOptimized">Whether it is optimized.</param>
/// <param name="SymbolStatus">Whether its symbols were found.</param>
public sealed record DapModule(JsonElement Id, string Name, string? Path = null, bool? IsOptimized = null, string? SymbolStatus = null);

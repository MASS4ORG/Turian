namespace Gaya.TextEditor.Dap;

/// <summary>A breakpoint the user set in a source file, with what the adapter last said about it.</summary>
/// <param name="Id">The store's id for it, which stays while the breakpoint moves.</param>
/// <param name="Path">The full path of the file, spelled as the store first saw it.</param>
/// <param name="Line">The line the user set it on, one-based.</param>
/// <param name="Column">The column, when the user chose one.</param>
/// <param name="Condition">An expression that must be true to stop.</param>
/// <param name="HitCondition">An expression on the hit count that must be true to stop.</param>
/// <param name="LogMessage">A message to log instead of stopping, making it a logpoint.</param>
/// <param name="Enabled">Whether it is sent to the adapter at all.</param>
/// <param name="Verified">Whether the adapter could set it.</param>
/// <param name="AdapterId">The adapter's id for it in the current session.</param>
/// <param name="ActualLine">The line the adapter put it on, when that differs from the one asked for.</param>
/// <param name="Message">Why the adapter did not verify it.</param>
public sealed record SourceBreakpoint(
    int Id,
    string Path,
    int Line,
    int? Column = null,
    string? Condition = null,
    string? HitCondition = null,
    string? LogMessage = null,
    bool Enabled = true,
    bool Verified = false,
    int? AdapterId = null,
    int? ActualLine = null,
    string? Message = null)
{
    /// <summary>The line to draw it on: where the adapter put it, else where the user did.</summary>
    public int EffectiveLine => ActualLine ?? Line;

    /// <summary>The breakpoint with everything the adapter said about it forgotten.</summary>
    public SourceBreakpoint WithoutAdapterState() =>
        this with { Verified = false, AdapterId = null, ActualLine = null, Message = null };
}

/// <summary>Why a <see cref="BreakpointStore"/> raised its change event.</summary>
public enum BreakpointChangeKind
{
    /// <summary>The user's breakpoints changed, so the adapter must be told.</summary>
    Edited,

    /// <summary>Only what the adapter said about the breakpoints changed.</summary>
    Verification,
}

/// <summary>A change of a <see cref="BreakpointStore"/>.</summary>
/// <param name="Paths">The files whose breakpoints changed.</param>
/// <param name="Kind">What changed about them.</param>
public sealed record BreakpointsChange(IReadOnlyList<string> Paths, BreakpointChangeKind Kind);

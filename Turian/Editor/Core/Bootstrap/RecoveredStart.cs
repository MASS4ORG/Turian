namespace Turian.Editor.Core;

/// <summary>
/// Registered when Studio was reopened after closing abnormally. Opening a project then skips its initial script
/// compile, so the code that may have caused the crash does not run again; a source change or the recompile command
/// loads the scripts.
/// </summary>
public sealed record RecoveredStart;

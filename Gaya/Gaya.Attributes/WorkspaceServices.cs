namespace Gaya.Sdk;

/// <summary>
/// Opens a source file at a position, in the host's own editor when one claims it and elsewhere otherwise, so a panel
/// that links to code does not decide where code opens.
/// </summary>
public interface ISourceOpener
{
    /// <summary>Whether a document kind of the host would open the file as a tab.</summary>
    /// <param name="path">Path of the source file.</param>
    bool CanOpenInStudio(string path);

    /// <summary>Opens a file and places the caret on a position when the editor that opens it can.</summary>
    /// <param name="path">Path of the source file.</param>
    /// <param name="line">The 1-based line to reveal, or 0 for no position.</param>
    /// <param name="column">The 1-based column to reveal, or 0 for the start of the line.</param>
    /// <param name="cancellation">Stops waiting for an external editor to start.</param>
    /// <returns>Whether something opened the file; a failure is also reported to the user.</returns>
    Task<bool> OpenAsync(string path, int line = 0, int column = 0, CancellationToken cancellation = default);
}

/// <summary>The files an application has open as documents, which the host keeps for each workspace folder.</summary>
public interface IOpenFiles
{
    /// <summary>
    /// The absolute paths in tab order, or null while the application remembers its documents itself.
    /// </summary>
    IReadOnlyList<string>? Files { get; }

    /// <summary>The path of the file in front, or null when it is something else.</summary>
    string? Active { get; }

    /// <summary>Opens a file as a document, or brings it to the front; a file no editor claims is left alone.</summary>
    /// <param name="path">The absolute path.</param>
    void Open(string path);

    /// <summary>Closes every document after the user decided about unsaved work; cancelling closes nothing.</summary>
    /// <param name="closed">Runs once all are closed.</param>
    void CloseAll(Action closed);
}

/// <summary>The folder the host works on and the facts about it that bricks agree on without knowing each other.</summary>
public interface IWorkspaceContext
{
    /// <summary>The absolute path of the open folder, or null when none is open.</summary>
    string? RootPath { get; }

    /// <summary>Well-known facts about the folder by name, see <see cref="WorkspaceProperties"/>; empty when unknown.</summary>
    IReadOnlyDictionary<string, string> Properties { get; }

    /// <summary>Raised after the root or a property changed.</summary>
    event Action? Changed;
}

/// <summary>Optional companion of <see cref="IWorkspaceContext"/> for the host code that knows what is open.</summary>
public interface IWorkspaceContextWriter
{
    /// <summary>Replaces the root and the properties; <see cref="IWorkspaceContext.Changed"/> is raised only if they differ.</summary>
    /// <param name="root">The absolute path of the open folder, or null when none is open.</param>
    /// <param name="properties">The facts about the folder; copied.</param>
    void Set(string? root, IReadOnlyDictionary<string, string> properties);
}

/// <summary>The names of the well-known <see cref="IWorkspaceContext.Properties"/>.</summary>
public static class WorkspaceProperties
{
    /// <summary>The absolute path of the .NET solution file that lists the folder's code projects.</summary>
    public const string DotnetSolution = "dotnet.solution";
}

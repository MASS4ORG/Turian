namespace Gaya.Sdk;

/// <summary>What the user asked to open: a folder and, when they named one, the solution or project file in it.</summary>
/// <param name="Folder">The absolute path of the folder to work on.</param>
/// <param name="File">The absolute path of the solution or project file the user named, or null.</param>
public sealed record WorkspaceOpenRequest(string Folder, string? File = null);

/// <summary>
/// A way of working on a folder, such as a plain folder, a .NET solution or an engine project. Bricks contribute kinds as
/// <c>IWorkspaceKind</c> services, and the host opens a folder with the kind that recognizes it best.
/// </summary>
public interface IWorkspaceKind
{
    /// <summary>The stable identifier of the kind.</summary>
    string Id { get; }

    /// <summary>The name shown to the user.</summary>
    string DisplayName { get; }

    /// <summary>How well the kind recognizes a folder: 0 when it does not, and the highest score wins.</summary>
    /// <param name="folder">The absolute path of the folder.</param>
    int Detect(string folder);

    /// <summary>Whether this kind, while open in a window, can let another kind take that window over.</summary>
    /// <param name="next">The kind about to open.</param>
    bool CanHandOver(IWorkspaceKind next);

    /// <summary>Whether <see cref="Open"/> itself settles unsaved work and replaces the open documents.</summary>
    bool ReplacesDocuments => false;

    /// <summary>Makes the folder the open workspace.</summary>
    /// <param name="request">The folder and the file the user named in it.</param>
    void Open(WorkspaceOpenRequest request);
}

/// <summary>Opens whatever the user points at, choosing the window and the kind that handle it.</summary>
public interface IWorkspaceOpener
{
    /// <summary>
    /// Opens a folder, a solution or project file (its folder becomes the workspace), or any other file (it opens
    /// as a document and the workspace stays).
    /// </summary>
    /// <param name="path">The path to open; relative paths resolve against the current directory.</param>
    void Open(string path);

    /// <summary>Opens a path in a new window of the application, whatever is open here.</summary>
    /// <param name="path">The path to open; relative paths resolve against the current directory.</param>
    void OpenInNewWindow(string path);
}

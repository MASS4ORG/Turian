using System.Security.Cryptography;
using System.Text;

namespace Gaya.Host;

/// <summary>
/// Ties the open files to the workspace they were opened in: opening another folder in this window asks about unsaved
/// work, closes the documents of the folder being left and opens the files the new folder had open last.
/// </summary>
public sealed class WorkspaceFileTabs
{
    sealed record Session(string Root, IReadOnlyList<string> Files, string? Active);

    readonly IWorkspaceContext workspace;
    readonly IOpenFiles? files;
    readonly ILogger logger;
    readonly string directory;
    Session? last;

    /// <summary>Creates the service.</summary>
    /// <param name="workspace">What is open.</param>
    /// <param name="files">The open files of the application; null when it has no documents.</param>
    /// <param name="logger">Where a list that cannot be read or written is reported.</param>
    /// <param name="directory">Where the lists are kept; null keeps them with the user's settings.</param>
    public WorkspaceFileTabs(IWorkspaceContext workspace, IOpenFiles? files, ILogger logger, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(logger);

        (this.workspace, this.files, this.logger) = (workspace, files, logger);
        this.directory = directory ?? UserConfigPath.For("open-files");
    }

    /// <summary>Writes down the open files of the workspace when they changed; called once a frame.</summary>
    public void Remember()
    {
        if (RecentWorkspacesSettings.Normalize(workspace.RootPath) is not { } root || files?.Files is not { } open
            || (last is not null && last.Root == root && last.Active == files.Active && last.Files.SequenceEqual(open)))
        {
            return;
        }

        last = new Session(root, open, files.Active);
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(PathFor(root), JsonSerializer.Serialize(last));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remember the open files of {Folder}", root);
        }
    }

    /// <summary>
    /// Opens a folder in this window with its own files; cancelling the question keeps the current one.
    /// </summary>
    /// <param name="folder">The folder about to open.</param>
    /// <param name="open">Makes the folder the workspace.</param>
    public void Switch(string folder, Action open)
    {
        ArgumentNullException.ThrowIfNull(open);

        var next = RecentWorkspacesSettings.Normalize(folder);
        var current = RecentWorkspacesSettings.Normalize(workspace.RootPath);
        if (files is null || next is null || RecentWorkspacesSettings.PathComparer.Equals(next, current))
        {
            open();
        }
        else if (current is null)
        {
            // Files opened before any folder belong to none, so they stay.
            open();
            Restore(next, files);
        }
        else
        {
            Remember();
            files.CloseAll(() =>
            {
                open();
                Restore(next, files);
            });
        }
    }

    void Restore(string root, IOpenFiles into)
    {
        if (Read(root) is not { } session)
        {
            return;
        }

        foreach (var file in session.Files.Where(File.Exists))
        {
            into.Open(file);
        }

        if (session.Active is { } active && File.Exists(active))
        {
            into.Open(active);
        }
    }

    Session? Read(string root)
    {
        var path = PathFor(root);
        try
        {
            return File.Exists(path)
                && JsonSerializer.Deserialize<Session>(File.ReadAllText(path)) is { Files: not null } session
                ? session
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "Could not read the open files of {Folder}", root);
            return null;
        }
    }

    // One file for each folder, so two windows on different folders never write the same one.
    string PathFor(string root) => Path.Combine(directory,
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16] + ".json");
}

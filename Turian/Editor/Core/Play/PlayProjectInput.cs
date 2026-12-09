using MASS4.Bricks;

namespace Turian.Editor.Core;

/// <summary>
/// A persistent mirror of the project inputs one Play worker reads, kept in the project's cache so the worker's
/// import and compile caches survive between sessions. Holds an exclusive lock on the mirror until disposed.
/// </summary>
public sealed class PlayProjectInput : IDisposable
{
    const string MirrorDirectoryName = "play-input";
    const string LockFileName = ".lock";
    const string PlayPackagesDirectoryName = "PlayPackages";

    static readonly HashSet<string> ProjectBuildFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Packages.props",
        "Directory.Build.rsp",
        "MSBuild.rsp",
        "global.json",
        "NuGet.Config",
    };

    // Directories never copied from the source; they are build output or caches that the mirror keeps.
    static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
        { ".Cache", ".git", "bin", "obj" };

    // Entries the mirror never deletes, even when the source has no counterpart.
    static readonly HashSet<string> KeptEntries = new(StringComparer.OrdinalIgnoreCase)
        { ".Cache", ".git", "bin", "obj", PlayPackagesDirectoryName, LockFileName };

    readonly string root;
    readonly string source;
    readonly FileStream lockFile;

    PlayProjectInput(string root, string source, FileStream lockFile)
    {
        this.root = root;
        this.source = source;
        this.lockFile = lockFile;
    }

    /// <summary>Gets the mirror directory the worker runs in.</summary>
    public string ProjectPath => root;

    /// <summary>Gets the full path of the project folder the mirror was synced from.</summary>
    public string SourcePath => source;

    /// <summary>
    /// Gets the order-independent fingerprint of the source files last synced. It sums a hash of each source file's
    /// path, length and write time, so it changes when any source file changes and never reads the mirror.
    /// </summary>
    public long Fingerprint { get; private set; }

    /// <summary>Syncs the project's code, assets, settings and packages into the play-input mirror.</summary>
    /// <param name="settings">The open project settings.</param>
    /// <returns>The locked mirror; dispose it after the worker exits.</returns>
    /// <exception cref="IOException">Another Play session already holds this project's mirror.</exception>
    public static PlayProjectInput Prepare(IAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.ProjectAbsoluteDir);
        var source = Path.GetFullPath(settings.ProjectAbsoluteDir);
        if (!Directory.Exists(Path.Combine(source, "Assets")))
        {
            throw new DirectoryNotFoundException($"Project assets were not found at {source}.");
        }

        var root = Path.Combine(source, ".Cache", MirrorDirectoryName);
        Directory.CreateDirectory(root);
        var lockFile = Lock(root);
        var input = new PlayProjectInput(root, source, lockFile);
        try
        {
            input.SyncSources();
            return input;
        }
        catch
        {
            lockFile.Dispose();
            throw;
        }
    }

    /// <summary>Re-runs the sync under the held lock, so a standby worker can tell whether its inputs are stale.</summary>
    /// <returns>The fingerprint of the source files after the sync.</returns>
    public long Sync()
    {
        SyncSources();
        return Fingerprint;
    }

    /// <summary>Releases the mirror lock. The mirror stays on disk so the next session reuses its caches.</summary>
    public void Dispose() => lockFile.Dispose();

    void SyncSources()
    {
        Fingerprint = 0;
        SyncBuildFiles(source, root);
        SyncDirectory(Path.Combine(source, "Assets"), Path.Combine(root, "Assets"));
        var packages = Path.Combine(source, ProjectManifest.DirectoryName);
        var mirrorPackages = Path.Combine(root, ProjectManifest.DirectoryName);
        if (Directory.Exists(packages))
        {
            SyncDirectory(packages, mirrorPackages);
            SnapshotLocalPackages(source, root, packages);
        }
        else if (Directory.Exists(mirrorPackages))
        {
            Directory.Delete(mirrorPackages, recursive: true);
        }
    }

    static FileStream Lock(string root)
    {
        try
        {
            return new FileStream(Path.Combine(root, LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException exception)
        {
            throw new IOException($"Another Play session is already using the play input at {root}. "
                + "Stop its Play session or close its Studio before starting this one.", exception);
        }
    }

    void SyncDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            if (IsReparsePoint(file))
            {
                continue;
            }
            var name = Path.GetFileName(file);
            CopyFileIfChanged(file, Path.Combine(destination, name));
            _ = kept.Add(name);
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (SkippedDirectories.Contains(name) || IsReparsePoint(directory))
            {
                continue;
            }
            SyncDirectory(directory, Path.Combine(destination, name));
            _ = kept.Add(name);
        }
        Prune(destination, kept);
    }

    void SyncBuildFiles(string source, string destination)
    {
        foreach (var name in ProjectBuildFiles)
        {
            var file = Path.Combine(source, name);
            if (File.Exists(file) && !IsReparsePoint(file))
            {
                CopyFileIfChanged(file, Path.Combine(destination, name));
            }
            else
            {
                File.Delete(Path.Combine(destination, name));
            }
        }
    }

    // Copies only when size or write time differ, and keeps the source write time so the next comparison matches.
    void CopyFileIfChanged(string source, string destination)
    {
        var from = new FileInfo(source);
        var to = new FileInfo(destination);
        Fingerprint += HashCode.Combine(from.FullName, from.Length, from.LastWriteTimeUtc.Ticks);
        if (to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc)
        {
            return;
        }
        File.Copy(source, destination, overwrite: true);
        File.SetLastWriteTimeUtc(destination, from.LastWriteTimeUtc);
    }

    static void Prune(string destination, IReadOnlySet<string> kept)
    {
        foreach (var file in Directory.EnumerateFiles(destination))
        {
            var name = Path.GetFileName(file);
            if (!kept.Contains(name) && !KeptEntries.Contains(name))
            {
                File.Delete(file);
            }
        }
        foreach (var directory in Directory.EnumerateDirectories(destination))
        {
            var name = Path.GetFileName(directory);
            if (!kept.Contains(name) && !KeptEntries.Contains(name))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    void SnapshotLocalPackages(string source, string destination, string sourcePackages)
    {
        var (manifest, _) = ProjectManifest.Load(source);
        var destinationPackages = Path.Combine(destination, ProjectManifest.DirectoryName);
        var playPackages = Path.Combine(destinationPackages, PlayPackagesDirectoryName);
        var local = manifest.Dependencies
            .Where(static pair => pair.Value?.StartsWith("file:", StringComparison.OrdinalIgnoreCase) == true)
            .Select(static pair => (pair.Key, Path: pair.Value![5..], IsLink: false))
            .Concat(manifest.Links.Select(static pair => (pair.Key, Path: pair.Value, IsLink: true)));
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, path, isLink) in local)
        {
            var absolute = Path.GetFullPath(path, sourcePackages);
            var isArchive = !isLink && Path.GetExtension(absolute).Equals(BrickArchive.Extension,
                StringComparison.OrdinalIgnoreCase);
            if (!Directory.Exists(absolute) && !(isArchive && File.Exists(absolute)))
            {
                throw new FileNotFoundException($"Local package {id} was not found at {absolute}.", absolute);
            }

            if (IsWithin(absolute, sourcePackages))
            {
                continue;
            }

            var copy = Path.Combine(playPackages, id);
            if (!IsWithin(Path.GetFullPath(copy), playPackages))
            {
                throw new InvalidDataException($"Local package id '{id}' is not a safe path.");
            }
            if (isArchive)
            {
                copy += BrickArchive.Extension;
                Directory.CreateDirectory(playPackages);
                CopyFileIfChanged(absolute, copy);
            }
            else
            {
                SyncDirectory(absolute, copy);
            }
            _ = kept.Add(Path.GetFileName(copy));
            var relative = Path.GetRelativePath(destinationPackages, copy).Replace('\\', '/');
            manifest.Dependencies[id] = $"file:{relative}";
            _ = manifest.Links.Remove(id);
        }

        if (Directory.Exists(playPackages))
        {
            Prune(playPackages, kept);
        }
        File.Delete(Path.Combine(destinationPackages, ProjectManifest.UserFileName));
        File.Delete(Path.Combine(destinationPackages, ProjectManifest.LinksFileName));
        manifest.Save(destination);
    }

    static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    static bool IsWithin(string path, string parent)
    {
        var relative = Path.GetRelativePath(parent, path);
        return relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }
}

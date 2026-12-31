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
    const string StagedFileName = ".staged";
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
        { ".Cache", ".git", "bin", "obj", PlayPackagesDirectoryName, LockFileName, StagedFileName };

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
    /// path, length and write time, so it changes when any source file but a scene changes and never reads the mirror.
    /// </summary>
    public long Fingerprint { get; private set; }

    /// <summary>
    /// Syncs the project's code, assets, settings and packages into the play-input mirror, and shares the editor's
    /// finished imports with it.
    /// </summary>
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

    /// <summary>
    /// Copies new and changed assets while a worker plays, so it can pick up what was saved. Nothing is deleted, since
    /// the worker may still load it, and <see cref="Fingerprint"/> keeps describing what the worker started from.
    /// </summary>
    public void SyncAssets()
    {
        var fingerprint = Fingerprint;
        try
        {
            SyncDirectory(Path.Combine(source, "Assets"), Path.Combine(root, "Assets"), prune: false);
        }
        finally
        {
            Fingerprint = fingerprint;
        }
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
        SyncImports();
    }

    // The worker would otherwise import every asset again. "Newer", since the worker rewrites its own manifests.
    void SyncImports()
    {
        var imports = Path.GetDirectoryName(AssetImporter.ImportDirectoryOf(source, Guid.Empty));
        if (!Directory.Exists(imports))
        {
            return;
        }
        foreach (var directory in Directory.EnumerateDirectories(imports))
        {
            var manifest = Path.Combine(directory, AssetImporter.ImportManifestFileName);
            var target = Path.Combine(root, Path.GetRelativePath(source, directory));
            var targetManifest = Path.Combine(target, AssetImporter.ImportManifestFileName);
            // A missing file reads as the year 1601: no source manifest is never newer, no mirror one always older.
            if (File.GetLastWriteTimeUtc(manifest) <= File.GetLastWriteTimeUtc(targetManifest))
            {
                continue;
            }
            try
            {
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: true);
                }
                ShareDirectory(directory, target, link: true);
                // Copied, as importers rewrite it in place, and last, so an interrupted share is redone.
                File.Copy(manifest, targetManifest);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The editor is rewriting this import; the next sync sees it again.
            }
        }
    }

    // An import replaces its files rather than writing into them, so they can be hard links; child assets cannot.
    static void ShareDirectory(string from, string to, bool link)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            var name = Path.GetFileName(file);
            if (name != AssetImporter.ImportManifestFileName)
            {
                LinkOrCopy(file, Path.Combine(to, name), link);
            }
        }
        foreach (var directory in Directory.EnumerateDirectories(from))
        {
            var name = Path.GetFileName(directory);
            ShareDirectory(directory, Path.Combine(to, name),
                link && name != AssetImporter.ChildAssetsDirectoryName);
        }
    }

    static void LinkOrCopy(string file, string target, bool link)
    {
        if (link)
        {
            try
            {
                _ = File.CreateHardLink(target, file);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or PlatformNotSupportedException)
            {
                // Another file system, or one without hard links.
            }
        }
        File.Copy(file, target, overwrite: true);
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

    void SyncDirectory(string source, string destination, bool prune = true)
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
            SyncDirectory(directory, Path.Combine(destination, name), prune);
            _ = kept.Add(name);
        }
        if (prune)
        {
            Prune(destination, kept);
        }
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
        Fingerprint += HashCode.Combine(from.FullName, Revision(from));
        if (to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc)
        {
            return;
        }
        // Moved into place whole, as a playing worker may be reading the previous version.
        var staged = Path.Combine(root, StagedFileName);
        File.Copy(source, staged, overwrite: true);
        File.SetLastWriteTimeUtc(staged, from.LastWriteTimeUtc);
        if (to.Exists)
        {
            // Unlike a move, a replace succeeds on Windows while a worker holds the destination open.
            File.Replace(staged, destination, null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(staged, destination);
        }
    }

    // The worker reads a scene when it loads it, so saving one, which also rewrites its meta, keeps the prepared worker.
    static long Revision(FileInfo file)
    {
        if (file.Name.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        return file.Name.EndsWith(".prefab.meta", StringComparison.OrdinalIgnoreCase)
            ? File.ReadAllText(file.FullName).GetHashCode(StringComparison.Ordinal)
            : HashCode.Combine(file.Length, file.LastWriteTimeUtc.Ticks);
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

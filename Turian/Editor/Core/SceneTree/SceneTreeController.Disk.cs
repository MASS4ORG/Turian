namespace Turian.Editor.Core;

// Open scenes and prefabs whose file something other than Studio changed or removed.
public sealed partial class SceneTreeController
{
    sealed class SceneFile(Prefab asset, TrackedFile file)
    {
        public Prefab Asset { get; } = asset;

        public TrackedFile File { get; } = file;

        public bool IsMissing { get; set; }

        // Only the deletion made the scene modified, so a file that comes back makes it clean again.
        public bool WasClean { get; set; }

        public string? Conflict { get; set; }
    }

    readonly Dictionary<Guid, SceneFile> sceneFiles = [];

    /// <summary>
    /// Raised when an open scene is read again from its file: the scene's asset id, the old root and the new one.
    /// </summary>
    public event Action<Guid, Node, Node>? SceneReloaded;

    /// <summary>Why an open scene's content and its file disagree, or null when they do not.</summary>
    /// <param name="assetId">The scene's asset id.</param>
    /// <returns>The reason.</returns>
    public string? ConflictOf(Guid assetId) => sceneFiles.GetValueOrDefault(assetId)?.Conflict;

    /// <summary>Whether an open scene's file no longer holds what was loaded or saved.</summary>
    internal bool DiffersFromFile(Guid assetId) =>
        sceneFiles.GetValueOrDefault(assetId) is { } scene && (scene.Conflict is not null || scene.IsMissing);

    /// <summary>Whether an open scene comes from a file that <see cref="ReloadScene"/> can read.</summary>
    internal bool HasFile(Guid assetId) => sceneFiles.ContainsKey(assetId);

    /// <summary>
    /// Reads again the open scenes whose file changed, keeping the ones with unsaved edits, and marks the ones whose
    /// file is gone as modified. Nothing happens while the running scene shows. The studio calls it once a frame.
    /// </summary>
    public void CheckSceneFiles()
    {
        if (IsShowingRuntimeScene)
        {
            return;
        }

        foreach (var (id, scene) in sceneFiles.ToArray())
        {
            if (PathOf(scene.Asset) is not { } path)
            {
                continue;
            }

            if (path != scene.File.Path)
            {
                scene.File.MoveTo(path);
            }

            if (!File.Exists(path))
            {
                OnSceneFileMissing(scene);
                continue;
            }

            if (scene.IsMissing)
            {
                OnSceneFileBack(scene);
            }

            if (scene.File.ReadIfWritten() is { } text)
            {
                OnSceneFileWritten(id, scene, text);
            }
        }
    }

    /// <summary>Drops an open scene's content and reads its file.</summary>
    /// <param name="assetId">The scene's asset id.</param>
    /// <exception cref="InvalidOperationException">The scene has no file.</exception>
    public void ReloadScene(Guid assetId)
    {
        if (!sceneFiles.TryGetValue(assetId, out var scene) || !loadedSceneRoots.TryGetValue(assetId, out var old))
        {
            throw new InvalidOperationException("The scene has no file to read.");
        }

        var text = File.ReadAllText(scene.File.Path);
        var root = sceneManager.LoadNodeAsync(scene.File.Path).GetAwaiter().GetResult();
        loadedSceneRoots[assetId] = root;
        scene.File.Remember(text);
        scene.Conflict = null;
        scene.IsMissing = false;
        var current = CurrentAsset?.Id == assetId;
        if (current)
        {
            sceneRoot = root;
        }

        SceneReloaded?.Invoke(assetId, old, root);
        if (!current)
        {
            return;
        }

        SceneLoaded?.Invoke(CurrentSceneRoot);
        SelectionRestoreRequested?.Invoke(RememberedSelection());
    }

    /// <summary>Accepts the file as it is now, so the next save replaces it.</summary>
    internal void AcceptSceneFile(Guid assetId)
    {
        if (sceneFiles.GetValueOrDefault(assetId) is not { } scene)
        {
            return;
        }

        if (File.Exists(scene.File.Path))
        {
            scene.File.Remember(File.ReadAllText(scene.File.Path));
        }

        scene.Conflict = null;
    }

    string? PathOf(Prefab prefab) => settingsService.Settings?.ProjectAbsoluteDir is { Length: > 0 } project
        ? Path.GetFullPath(Path.Combine(project, prefab.RelativePath))
        : null;

    // A generated prefab's file is its model, which the importer follows.
    void TrackSceneFile(Prefab prefab)
    {
        if (prefab is TemporaryScene || PrefabOverrideOperations.IsImported(database, prefab.Id)
            || PathOf(prefab) is not { } path || !File.Exists(path))
        {
            return;
        }

        sceneFiles[prefab.Id] = new(prefab, new TrackedFile(path, File.ReadAllText(path)));
    }

    // False when the save would replace content Studio has not seen, which leaves the scene modified and in conflict.
    bool MayWriteScene(Prefab prefab, string? onDisk)
    {
        if (onDisk is null || !sceneFiles.TryGetValue(prefab.Id, out var scene) || scene.File.Holds(onDisk))
        {
            return true;
        }

        scene.Conflict ??= AssetAutoSave.ChangedOnDisk;
        prefab.MarkModified();
        Log.Logger.LogWarning("{Path} changed on disk; it is not overwritten", prefab.RelativePath);
        return false;
    }

    void SceneWritten(Guid assetId, string text)
    {
        if (sceneFiles.GetValueOrDefault(assetId) is { } scene)
        {
            scene.File.Remember(text);
            scene.Conflict = null;
            scene.IsMissing = false;
        }
    }

    void OnSceneFileMissing(SceneFile scene)
    {
        var asset = scene.Asset;
        if (database.TryGetAsset(asset.Id, out var record) && record is not null
            && Path.GetFullPath(record.SourceRelativePath, record.ProjectRootPath) is var moved && File.Exists(moved))
        {
            asset.RenameTo(Path.GetRelativePath(settingsService.Settings!.ProjectAbsoluteDir, moved));
            return;
        }

        if (scene.IsMissing || assetManager.IsReadOnly(asset.Id))
        {
            return;
        }

        scene.IsMissing = true;
        scene.WasClean = !asset.IsModified;
        scene.Conflict = null;
        assetManager.AlterAsset(asset);
    }

    void OnSceneFileBack(SceneFile scene)
    {
        scene.IsMissing = false;
        scene.File.MoveTo(scene.File.Path);
        if (scene.WasClean)
        {
            assetManager.MarkClean(scene.Asset.Id);
        }
    }

    void OnSceneFileWritten(Guid id, SceneFile scene, string text)
    {
        scene.File.Seen();
        if (scene.File.Holds(text))
        {
            scene.Conflict = null;
            return;
        }

        if (scene.Asset.IsModified)
        {
            scene.Conflict = AssetAutoSave.ChangedOnDisk;
            Log.Logger.LogWarning("{Path} changed on disk and has unsaved edits; it is not overwritten",
                scene.Asset.RelativePath);
            return;
        }

        try
        {
            ReloadScene(id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            scene.Conflict = $"{AssetAutoSave.ChangedOnDisk} It cannot be read: {ex.Message}";
            Log.Logger.LogWarning(ex, "{Path} changed on disk and cannot be read", scene.Asset.RelativePath);
        }
    }
}

namespace Turian.Editor.Core;

/// <summary>
/// Keeps a copy of each modified scene under the project's <c>.Cache/recovery</c> folder, so an abnormal end loses only
/// the edits since the last copy. A copy is removed when its scene is saved, discarded or found clean. One that survives
/// an abnormal end is restored on the next open as unsaved work. The asset file itself is never written here.
/// </summary>
// shortcut: autosaves every 5 s, so up to 5 s of edits can be lost; save on each undo step if that matters.
[InternalService(InternalServiceLifetime.Singleton)]
public sealed class SceneRecovery
{
    /// <summary>How long modified scenes go between copies.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    readonly AssetWorkspace workspace;
    readonly AssetManager assets;
    readonly SceneTreeController sceneTree;
    readonly ISceneManager sceneManager;
    readonly AssetDatabase database;
    readonly SettingsService settings;
    readonly TimeSpan every;
    readonly Stopwatch sinceCopy = Stopwatch.StartNew();
    readonly Dictionary<Guid, string> copied = [];
    readonly HashSet<string> reported = [];

    /// <summary>Connects to the workspace and the asset manager, so saves and discards remove their copies.</summary>
    /// <param name="workspace">The open documents, whose modified scenes are copied.</param>
    /// <param name="assets">Reports saves, which remove the copies.</param>
    /// <param name="sceneTree">Serializes the loaded hierarchy of each scene.</param>
    /// <param name="sceneManager">Loads a copy back as a hierarchy.</param>
    /// <param name="database">Finds the asset a copy belongs to.</param>
    /// <param name="settings">Names the open project, which holds the copies.</param>
    /// <param name="every">How long modified scenes go between copies; <see cref="Interval"/> when null.</param>
    public SceneRecovery(AssetWorkspace workspace, AssetManager assets, SceneTreeController sceneTree,
        ISceneManager sceneManager, AssetDatabase database, SettingsService settings, TimeSpan? every = null)
    {
        this.workspace = workspace;
        this.assets = assets;
        this.sceneTree = sceneTree;
        this.sceneManager = sceneManager;
        this.database = database;
        this.settings = settings;
        this.every = every ?? Interval;
        assets.AssetSaved += OnAssetSaved;
        workspace.Discarded += OnDiscarded;
    }

    /// <summary>Whether a copy is due, so a host can wake up to make it.</summary>
    public bool IsDue => sinceCopy.Elapsed >= every;

    /// <summary>Copies each modified open scene that changed since its last copy; forgets the copies of clean ones.</summary>
    public void Tick()
    {
        if (!IsDue)
        {
            return;
        }

        sinceCopy.Restart();
        if (Folder is null)
        {
            return;
        }

        foreach (var document in workspace.Documents.ToList())
        {
            if (document.Asset is not Prefab scene || scene is TemporaryScene || document.IsReadOnly)
            {
                continue;
            }

            if (document.IsDirty)
            {
                Copy(scene);
            }
            else
            {
                Forget(scene.Id);
            }
        }
    }

    /// <summary>Removes a scene's copy, because the scene was saved, discarded or found clean.</summary>
    /// <param name="assetId">The scene's asset id.</param>
    public void Forget(Guid assetId)
    {
        copied.Remove(assetId);
        if (PathOf(assetId) is { } path)
        {
            Delete(path);
        }
    }

    /// <summary>Removes every copy of the open project, on a clean exit.</summary>
    public void ForgetAll()
    {
        copied.Clear();
        if (Folder is { } folder && Directory.Exists(folder))
        {
            foreach (var file in Directory.GetFiles(folder, "*.asset"))
            {
                Delete(file);
            }
        }
    }

    /// <summary>
    /// Opens each scene whose copy survived an abnormal end, with the copied content, marked as modified. A copy that
    /// cannot be loaded is kept and logged.
    /// </summary>
    public void Restore()
    {
        if (Folder is not { } folder || !Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(folder, "*.asset"))
        {
            RestoreFile(file);
        }
    }

    /// <summary>The folder holding the copies of the open project, or null when no project is open.</summary>
    string? Folder => settings.Settings is { } project
        ? Path.Combine(project.ProjectAbsoluteDir, ".Cache", "recovery")
        : null;

    string? PathOf(Guid assetId) => Folder is { } folder ? Path.Combine(folder, $"{assetId:D}.asset") : null;

    void Copy(Prefab scene)
    {
        try
        {
            if (sceneTree.SerializeScene(scene.Id) is not { } text || copied.GetValueOrDefault(scene.Id) == text)
            {
                return;
            }

            Directory.CreateDirectory(Folder!);
            AtomicFile.WriteAllText(PathOf(scene.Id)!, text);
            copied[scene.Id] = text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (reported.Add($"{scene.Id}: {ex.Message}"))
            {
                Log.Logger.LogError(ex, "Could not copy the unsaved changes of {Scene}", scene.RelativePath);
            }
        }
    }

    void RestoreFile(string file)
    {
        if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var id)
            || !database.TryGetAsset(id, out var record) || record is null
            || AssetReferenceQuery.CreateAsset(record) is not Prefab scene)
        {
            Log.Logger.LogWarning("Unsaved changes in {Path} match no scene of this project; the file is kept", file);
            return;
        }

        try
        {
            workspace.Open(scene);
            var root = sceneManager.LoadNodeAsync(file).GetAwaiter().GetResult();
            sceneTree.ReplaceSceneRoot(id, root);
            assets.AlterAsset(scene);
            Log.Logger.LogInformation("Restored unsaved changes of {Name}. Save to keep them.", scene.DisplayName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Logger.LogError(ex, "Could not restore the unsaved changes in {Path}; the file is kept", file);
        }
    }

    void Delete(string path)
    {
        try
        {
            // File.Delete ignores a missing file but throws when the folder is missing; Tick forgets clean scenes every cycle.
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Logger.LogWarning(ex, "Could not remove the recovery copy {Path}", path);
        }
    }

    void OnAssetSaved(Asset asset) => Forget(asset.Id);

    void OnDiscarded(AssetWrapper document)
    {
        if (document.Asset is { } asset)
        {
            Forget(asset.Id);
        }
    }
}

namespace Turian.Editor.Core;

/// <summary>How the workspace opens contributed documents, and reads and writes the sources behind its tabs.</summary>
public sealed partial class AssetWorkspace
{
    /// <summary>The contributed kind that edits a source file, or null when asset tabs are what opens it.</summary>
    /// <param name="sourcePath">Absolute path of the source file.</param>
    public IWorkspaceDocumentKind? KindFor(string sourcePath) => types.KindFor(sourcePath);

    static Asset? LoadMetadata(string sourcePath)
    {
        try
        {
            return Asset.Load(sourcePath + ".meta");
        }
        catch (Exception ex)
        {
            Log.Logger.LogWarning(ex, "No asset metadata could be read for {Path}", sourcePath);
            return null;
        }
    }

    // A file without metadata is no asset: its id comes from its path.
    AssetWrapper? OpenFile(IWorkspaceDocumentKind kind, string path, bool readOnly)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        return OpenContributed(kind, path, DocumentIds.ForFile(path), readOnly || IsDependency(path));
    }

    // A solution can hold projects outside its folder, so out there only what tools put on the machine is for reading:
    // restored packages, and what is in Gaya's own folder, such as the sources a language server decompiles.
    bool IsDependency(string path)
    {
        string?[] open = [settings.Settings?.ProjectAbsoluteDir, services?.GetService<IWorkspaceContext>()?.RootPath];
        return !open.Any(folder => !string.IsNullOrWhiteSpace(folder) && DocumentIds.IsInside(folder, path))
            && (DocumentIds.IsInside(BrickNuGetRestore.DefaultPackagesFolder(), path)
                || DocumentIds.IsInside(MASS4.Bricks.GayaConfig.Directory, path));
    }

    AssetWrapper? OpenContributed(IWorkspaceDocumentKind kind, string path, string documentId, bool readOnly)
    {
        if (Find(documentId) is { } open)
        {
            Activate(open);
            return open;
        }

        var isReadOnly = readOnly || IsReadOnlySource(path);
        var documentHistory = CreateHistory(DocumentIds.HistoryKey(documentId));
        IWorkspaceDocument opened;
        try
        {
            opened = kind.Open(new DocumentOpenContext(path, documentId, isReadOnly, documentHistory))
                     ?? throw new InvalidOperationException($"{kind.Id} returned no document.");
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Document kind {Kind} could not open {Path}", kind.Id, path);
            Report($"Could not open {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }

        var origin = new ContributedOrigin(kind, path, documentId, readOnly);
        var document = Add(new AssetWrapper(opened, documentHistory, isReadOnly, origin));
        Activate(document);
        return document;
    }

    // The asset manager drives the scene tree and inspector, which must let go of the scene behind another tab.
    void DeactivateAssets()
    {
        deactivatingAssets = true;
        try
        {
            assets.ActivateAsset(null);
        }
        finally
        {
            deactivatingAssets = false;
        }
    }

    bool IsReadOnlySource(string? path) =>
        path is not null && services?.GetService<AssetImporter>()?.IsSourceReadOnly(path) == true;

    internal string? SourcePathOf(Asset? asset) =>
        asset is null or TemporaryScene || settings.Settings?.ProjectAbsoluteDir is not { Length: > 0 } project
            ? null
            : Path.GetFullPath(Path.Combine(project, asset.RelativePath));

    internal DocumentSaveResult WriteAsset(AssetWrapper document, bool overwrite)
    {
        var asset = document.Asset!;
        if (overwrite)
        {
            services?.GetService<SceneTreeController>()?.AcceptSceneFile(asset.Id);
            var autoSave = services?.GetService<AssetAutoSave>();
            if (autoSave?.Conflicted(SourcePathOf(asset)) is { } edited)
            {
                autoSave.Overwrite(edited);
            }
        }

        assets.SaveAsset(asset);
        return asset.IsModified
            ? DocumentSaveResult.Failed($"{document.Title} could not be written.")
            : DocumentSaveResult.Saved;
    }

    // An asset that is still modified after its write stays open; the asset writers log why. The manager reports
    // success even when a writer marks the asset modified again, so only the asset itself is trusted.
    bool SaveBeforeClose(AssetWrapper document)
    {
        if (document is not { Asset: { } asset, IsReadOnly: false })
        {
            return Save(document).Succeeded;
        }

        assets.SaveAsset(asset);
        return !asset.IsModified;
    }

    // Closing and opening again makes every asset listener drop its cached content and read the source.
    internal void ReloadAsset(AssetWrapper document)
    {
        if (document.Asset is not { } asset || !documents.Contains(document))
        {
            return;
        }

        // A scene is read in place, which keeps its tab, camera and selection.
        if (services?.GetService<SceneTreeController>() is { } scenes && scenes.HasFile(asset.Id))
        {
            scenes.ReloadScene(asset.Id);
            document.History.Clear();
            assets.MarkClean(asset.Id);
            document.RefreshFromAsset();
            return;
        }

        var autoSave = services?.GetService<AssetAutoSave>();
        if (autoSave?.Conflicted(SourcePathOf(asset)) is { } conflicted)
        {
            autoSave.Reload(conflicted);
        }

        var previous = Active;
        reloading = document;
        try
        {
            assets.CloseAsset(asset);
            asset.MarkSaved();
            if (document.IsReadOnly)
            {
                assets.SetReadOnly(asset.Id);
            }

            assets.OpenAsset(asset);
        }
        finally
        {
            reloading = null;
        }

        if (previous is not null && !ReferenceEquals(previous, document))
        {
            Activate(previous);
        }
    }

    void Report(string message) =>
        services?.GetService<EditorNotifications>()?.Post(new EditorNotification(message, IsError: true));
}

namespace Turian.Editor.Core;

public sealed partial class SceneTreeController
{
    /// <summary>
    /// Updates the open scenes' instances of model prefabs a re-import changed, keeping their overrides. The importer
    /// may run on another thread, so the thread that owns the scenes calls this, once per frame.
    /// </summary>
    public void RefreshImportedPrefabs()
    {
        foreach (var (prefabId, previousJson) in assetImporter.TakeChangedPrefabs())
        {
            RefreshInstances(prefabId, previousJson);
        }
    }
}

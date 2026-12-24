namespace Gaya.Plugin.Turian;

/// <summary>Wakes the desktop GUI when editor services publish changes from background work.</summary>
public sealed class FrameRequestBridge : IDisposable
{
    readonly Action request;
    readonly AssetImporter importer;
    readonly BackgroundTaskManager tasks;
    readonly AssetWorkspace workspace;
    readonly IEditorSettings settings;
    readonly PlayModeService playMode;
    readonly StudioPlayProcessSession? processPlay;
    readonly SceneTreeController sceneTree;
    readonly SceneViewSettings? sceneView;
    readonly SceneTreeAdornmentCatalog? adornments;
    readonly Timer recoveryWake;
    bool disposed;

    /// <summary>Connects the GUI to the editor's live services until the window closes.</summary>
    public FrameRequestBridge(Gui gui, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(gui);
        ArgumentNullException.ThrowIfNull(services);
        request = gui.RequestFrame;
        importer = services.GetRequiredService<AssetImporter>();
        tasks = services.GetRequiredService<BackgroundTaskManager>();
        workspace = services.GetRequiredService<AssetWorkspace>();
        settings = services.GetRequiredService<IEditorSettings>();
        playMode = services.GetRequiredService<PlayModeService>();
        processPlay = services.GetService<StudioPlayProcessSession>();
        sceneTree = services.GetRequiredService<SceneTreeController>();
        sceneView = services.GetService<EditorCameraSettings>()?.View;
        adornments = services.GetService<SceneTreeAdornmentCatalog>();
        LogBuffer.Changed += request;
        importer.AssetsChanged += request;
        tasks.Changed += request;
        workspace.Changed += request;
        settings.Changed += request;
        playMode.StateChanged += OnPlayState;
        if (processPlay is not null)
        {
            processPlay.Changed += OnProcessPlayChanged;
        }
        sceneTree.FrameNodeRequested += OnFrameNode;
        sceneTree.SceneLoaded += OnSceneLoaded;
        if (adornments is not null)
        {
            adornments.Changed += request;
        }
        if (sceneView is not null)
        {
            sceneView.Changed += request;
        }

        // An idle Studio draws no frames, so a due scene copy or a playing game's next sync wakes it; both run on
        // the UI thread.
        var recovery = services.GetRequiredService<SceneRecovery>();
        recoveryWake = new Timer(_ =>
        {
            if (recovery.IsDue || processPlay?.IsActive == true)
            {
                request();
            }
        }, null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
    }

    void OnPlayState(PlayState _) => request();

    void OnProcessPlayChanged() => request();

    void OnFrameNode(Node _, FrameNodeOptions options) => request();

    void OnSceneLoaded(Node? _) => request();

    /// <summary>Disconnects callbacks before the window and its services are disposed.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        recoveryWake.Dispose();
        LogBuffer.Changed -= request;
        importer.AssetsChanged -= request;
        tasks.Changed -= request;
        workspace.Changed -= request;
        settings.Changed -= request;
        playMode.StateChanged -= OnPlayState;
        if (processPlay is not null)
        {
            processPlay.Changed -= OnProcessPlayChanged;
        }
        sceneTree.FrameNodeRequested -= OnFrameNode;
        sceneTree.SceneLoaded -= OnSceneLoaded;
        if (adornments is not null)
        {
            adornments.Changed -= request;
        }
        if (sceneView is not null)
        {
            sceneView.Changed -= request;
        }
    }
}

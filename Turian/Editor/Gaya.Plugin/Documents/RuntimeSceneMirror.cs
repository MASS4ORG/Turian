using System.Text;
using Turian.Editor.Core.Play;

namespace Gaya.Plugin.Turian;

/// <summary>
/// Shows the worker's running scene in the editor's own panels while the playing tab is active: it loads the scene as a
/// mirror, keeps it up to date, and sends what was edited in it back to the worker. One request is in flight at a time,
/// and an answer to a request that predates an edit is dropped.
/// </summary>
sealed class RuntimeSceneMirror : IDisposable
{
    static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    readonly StudioPlayProcessSession session;
    readonly SceneTreeController sceneTree;
    readonly NodeInspectorController inspector;
    readonly AssetManager assets;
    readonly IDocumentService documents;
    readonly ILogger? logger;
    Guid sessionId;
    Node? mirror;
    string baseline = "";
    byte[]? received;
    Task<(byte[]? Json, Node? Root)>? request;
    long requested;
    TimeSpan wait = Interval;
    bool failed;

    /// <summary>Creates the mirror; subscribe it before anything that reads the selection on a tab change.</summary>
    /// <param name="session">The play session whose worker owns the running scene.</param>
    /// <param name="sceneTree">Shows the mirror in place of the edited scene.</param>
    /// <param name="inspector">The selection, carried over between the two scenes by id.</param>
    /// <param name="assets">Told when the mirror's tree changed.</param>
    /// <param name="documents">The mirror shows only while the playing document is active.</param>
    /// <param name="logger">Receives a scene that cannot be shown.</param>
    public RuntimeSceneMirror(StudioPlayProcessSession session, SceneTreeController sceneTree,
        NodeInspectorController inspector, AssetManager assets, IDocumentService documents, ILogger? logger = null)
    {
        this.session = session;
        this.sceneTree = sceneTree;
        this.inspector = inspector;
        this.assets = assets;
        this.documents = documents;
        this.logger = logger;
        documents.ActiveChanged += OnActiveChanged;
    }

    bool Shown => mirror is not null && ReferenceEquals(sceneTree.CurrentSceneRoot, mirror);

    bool Plays(IDocument? document) =>
        session.IsActive && document is not null && session.PlayingDocumentId == document.Id;

    /// <summary>Runs one step of the loop on the UI thread; the window calls it each frame.</summary>
    public void Tick()
    {
        if (!session.IsActive || session.SessionId != sessionId)
        {
            Hide(keepSelection: true);
            sessionId = session.SessionId;
            (mirror, received, request, wait, failed) = (null, null, null, Interval, false);
        }

        if (!Plays(documents.Active))
        {
            return;
        }

        Show();
        if (request is { IsCompleted: true } answered)
        {
            request = null;
            Receive(answered);
        }

        if (request is null && session.IsReady && Stopwatch.GetElapsedTime(requested) >= wait)
        {
            Send();
        }
    }

    // The selection is left alone: the selection memory records it before this tab goes, and restores it after.
    void OnActiveChanged(IDocument? document)
    {
        if (!Plays(document))
        {
            Hide(keepSelection: false);
        }
        else if (mirror is not null && !Shown)
        {
            sceneTree.ShowRuntimeScene(mirror);
        }
    }

    void Show()
    {
        if (mirror is { } running && !Shown)
        {
            KeepingSelection(() => sceneTree.ShowRuntimeScene(running));
        }
    }

    void Hide(bool keepSelection)
    {
        if (!Shown)
        {
            return;
        }

        if (keepSelection)
        {
            KeepingSelection(sceneTree.ShowEditorScene);
        }
        else
        {
            sceneTree.ShowEditorScene();
        }
    }

    // Both scenes hold objects with the same ids.
    void KeepingSelection(Action swap)
    {
        var selected = inspector.SelectedNodes.Select(static node => node.Id).ToList();
        var active = inspector.SelectedNode?.Id;
        swap();
        if (selected.Count == 0 || sceneTree.CurrentSceneRoot is not { } root)
        {
            return;
        }

        var found = selected.Select(id => SceneTreeController.FindNodeById(root, id)).OfType<Node>().ToList();
        inspector.SelectMany(found, found.Find(node => node.Id == active));
    }

    void Send()
    {
        var patch = default(System.Text.Json.Nodes.JsonObject);
        if (mirror is not null && Serializer.Serialize(mirror) is var now && now != baseline)
        {
            patch = SceneMirror.Diff(baseline, now);
            baseline = now;
            received = null;
        }

        requested = Stopwatch.GetTimestamp();
        request = RequestAsync(session.SyncRuntimeAsync(patch), received, sceneTree.AssetLoader);
    }

    // Loading is most of a sync's cost and touches nothing on screen, so it happens off the UI thread.
    static async Task<(byte[]? Json, Node? Root)> RequestAsync(Task<byte[]?> answer, byte[]? last, IAssetLoader loader)
    {
        var json = await answer.ConfigureAwait(false);
        if (json is null || json.AsSpan().SequenceEqual("null"u8) || json.AsSpan().SequenceEqual(last))
        {
            return default;
        }

        return (json, Serializer.LoadData<Node>(Encoding.UTF8.GetString(json), loader)
            ?? throw new InvalidDataException("The running scene is empty."));
    }

    void Receive(Task<(byte[]? Json, Node? Root)> answered)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var (json, incoming) = answered.GetAwaiter().GetResult();
            if (incoming is null || mirror is not null && Serializer.Serialize(mirror) != baseline)
            {
                return;
            }

            if (mirror is null || mirror.Id != incoming.Id)
            {
                Open(incoming);
            }
            else
            {
                Update(mirror, incoming);
            }

            baseline = Serializer.Serialize(mirror);
            received = json;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (!failed)
            {
                logger?.LogWarning(error, "The running scene cannot be shown");
                failed = true;
            }
        }

        // shortcut: a sync runs on the UI thread, so big scenes refresh less often to stay under a tenth of it.
        wait = TimeSpan.FromTicks(Math.Max(Interval.Ticks, Stopwatch.GetElapsedTime(started).Ticks * 10));
    }

    // Loaded as the edited scene was, so nothing runs here that opening a scene would not.
    void Open(Node incoming)
    {
        if (sceneTree.EditorSceneRoot is { } edited)
        {
            incoming.AwakeLike(edited);
        }
        else
        {
            incoming.Awake(null);
        }

        mirror = incoming;
        KeepingSelection(() => sceneTree.ShowRuntimeScene(incoming));
    }

    void Update(Node root, Node incoming)
    {
        if (!SceneMirror.Sync(root, incoming).TreeChanged)
        {
            return;
        }

        var kept = inspector.SelectedNodes
            .Where(node => ReferenceEquals(SceneTreeController.FindNodeById(root, node.Id), node)).ToList();
        if (kept.Count != inspector.SelectedNodes.Count)
        {
            inspector.SelectMany(kept, inspector.SelectedNode);
        }

        assets.UpdateSelectedNode();
        inspector.RefreshSelection();
    }

    /// <inheritdoc />
    public void Dispose() => documents.ActiveChanged -= OnActiveChanged;
}

using System.Text.Json;

namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws and edits the playing hierarchy using only data received from its worker. The Inspector shows a runtime
/// node only while one is selected in the runtime tree; an editor selection made afterwards takes the Inspector back.
/// </summary>
sealed class RuntimeInspection
{
    readonly StudioPlayProcessSession session;
    readonly StudioLocalization text;
    readonly List<TreeItem> rows = [];
    TreeViewState tree = new();
    PlayRuntimeResult? frameResult;
    Guid frameSession;
    Guid? selected;
    long snapshotRequested;
    Edit? edit;
    string value = "";

    /// <summary>Creates the view and drops its runtime selection whenever the editor's selection changes.</summary>
    /// <param name="session">The play session whose worker supplies the hierarchy.</param>
    /// <param name="inspector">The editor selection that takes the Inspector back from a runtime node.</param>
    /// <param name="localization">Translates the view's strings; null leaves them in English.</param>
    public RuntimeInspection(StudioPlayProcessSession session, NodeInspectorController? inspector = null,
        StudioLocalization? localization = null)
    {
        this.session = session;
        text = localization ?? new StudioLocalization();
        if (inspector is not null)
        {
            inspector.Selection.Changed += ClearSelection;
        }
    }

    /// <summary>Forgets the runtime node, so the Inspector shows the editor's selection again.</summary>
    internal void ClearSelection()
    {
        selected = null;
        edit = null;
    }

    internal bool RenderTree(Gui gui, string? documentId)
    {
        if (!Prepare(gui, documentId))
        {
            return false;
        }

        if (frameResult is null)
        {
            DrawLine(gui, text.T("Loading runtime hierarchy"), "runtime/hierarchy/status");
            return true;
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            rows.Clear();
            AddRows(frameResult.Snapshot.Root, 0);
        }
        gui.TreeView(tree, rows, change =>
        {
            if (change.Item.Tag is PlayRuntimeNode node)
            {
                selected = node.Id;
                edit = null;
            }
        });
        return true;
    }

    internal bool RenderInspector(Gui gui, string? documentId)
    {
        if (!Prepare(gui, documentId))
        {
            return false;
        }

        // Without a runtime node picked, the Inspector shows the editor's own selection.
        if (selected is not { } id)
        {
            return false;
        }

        var snapshot = frameResult?.Snapshot;
        if (snapshot is null)
        {
            DrawLine(gui, text.T("Loading runtime hierarchy"), "runtime/inspector/status");
            return true;
        }

        if (Find(snapshot.Root, id) is not { } node)
        {
            return false;
        }

        DrawMember(gui, snapshot.SceneRevision, node.Id, null, "Name", JsonSerializer.Serialize(node.Name));
        DrawMember(gui, snapshot.SceneRevision, node.Id, null, "IsActive", JsonSerializer.Serialize(node.IsActive));
        foreach (var component in node.Components)
        {
            DrawLine(gui, component.Type, $"runtime/component/{component.Id}");
            foreach (var property in component.Properties)
            {
                if (property.Editable)
                {
                    DrawMember(gui, snapshot.SceneRevision, node.Id, component.Id, property.Name, property.JsonValue);
                }
                else
                {
                    DrawLine(gui, text.T("{0}: {1}", text.T(property.Name), property.JsonValue),
                        $"runtime/{component.Id}/{property.Name}");
                }
            }
        }

        if (edit is { } draft)
        {
            gui.TextInput(ref value, id: "runtime/inspector/value").ExpandWidth();
            if (gui.Button(text.T("Apply runtime edit"), id: "runtime/inspector/apply").Clicked)
            {
                _ = session.EditRuntimeAsync(draft.Revision, draft.NodeId, draft.ComponentId, draft.Member, value);
                edit = null;
            }
            if (gui.Button(text.T("Cancel"), id: "runtime/inspector/cancel").Clicked)
            {
                edit = null;
            }
        }
        if (session.RuntimeError is { } error)
        {
            DrawLine(gui, error, "runtime/inspector/error");
        }
        return true;
    }

    bool Prepare(Gui gui, string? documentId)
    {
        if (!session.IsActive || documentId is null || session.PlayingDocumentId != documentId)
        {
            return false;
        }
        if (gui.Pass == Pass.Pass1Build)
        {
            if (frameSession != session.SessionId)
            {
                frameSession = session.SessionId;
                selected = null;
                edit = null;
                tree = new TreeViewState();
                snapshotRequested = 0;
            }
            frameResult = session.RuntimeResult;
            if (session.IsReady && (snapshotRequested == 0 ||
                    Stopwatch.GetElapsedTime(snapshotRequested) >= TimeSpan.FromMilliseconds(250)))
            {
                snapshotRequested = Stopwatch.GetTimestamp();
                _ = session.RequestRuntimeSnapshotAsync();
            }
        }
        return true;
    }

    void AddRows(PlayRuntimeNode node, int depth)
    {
        rows.Add(new TreeItem(node.Id.ToString("N"), node.Name, depth, node.Children.Count > 0, Tag: node));
        foreach (var child in node.Children)
        {
            AddRows(child, depth + 1);
        }
    }

    void DrawMember(Gui gui, long revision, Guid nodeId, Guid? componentId, string member, string json)
    {
        if (gui.Button(text.T("{0}: {1}", text.T(member), json), id: $"runtime/{nodeId}/{componentId}/{member}").Clicked)
        {
            edit = new Edit(revision, nodeId, componentId, member);
            value = json;
        }
    }

    static PlayRuntimeNode? Find(PlayRuntimeNode node, Guid id)
    {
        if (node.Id == id)
        {
            return node;
        }
        foreach (var child in node.Children)
        {
            if (Find(child, id) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    static void DrawLine(Gui gui, string text, string id)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node(0, theme.Scale(22), id).ExpandWidth().Enter())
        {
            gui.DrawText(text, theme.Text(12), theme.Ink, centerInRect: false);
        }
    }

    sealed record Edit(long Revision, Guid NodeId, Guid? ComponentId, string Member);
}

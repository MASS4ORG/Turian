using System.Text.Json;

namespace Gaya.Plugin.Turian;

/// <summary>Draws and edits the playing hierarchy using only data received from its worker.</summary>
sealed class RuntimeInspection(StudioPlayProcessSession session, StudioLocalization? localization = null)
{
    readonly StudioLocalization text = localization ?? new StudioLocalization();
    readonly List<TreeItem> rows = [];
    TreeViewState tree = new();
    PlayRuntimeResult? frameResult;
    Guid frameSession;
    Guid? selected;
    long snapshotRequested;
    Edit? edit;
    string value = "";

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

        var snapshot = frameResult?.Snapshot;
        if (snapshot is null || selected is not { } id || Find(snapshot.Root, id) is not { } node)
        {
            DrawLine(gui, text.T("Select a runtime node"), "runtime/inspector/status");
            return true;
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

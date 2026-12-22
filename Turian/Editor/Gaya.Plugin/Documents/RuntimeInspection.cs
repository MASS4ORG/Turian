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
    FormModel? form;
    PlayRuntimeNode? formNode;
    long formRevision;
    bool showRuntimeInspector;
    FormRenderContext? formContext;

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

        if (gui.Pass == Pass.Pass1Build)
        {
            var snapshot = frameResult?.Snapshot;
            var node = selected is { } id && snapshot is not null ? Find(snapshot.Root, id) : null;
            showRuntimeInspector = selected.HasValue && (snapshot is null || node is not null);
            if (node is not null && snapshot is not null &&
                (!ReferenceEquals(formNode, node) || formRevision != snapshot.SceneRevision))
            {
                var revision = snapshot.SceneRevision;
                form = PlayRuntimeForms.Build(node, (component, member, json) =>
                    _ = session.EditRuntimeAsync(revision, node.Id, component, member, json));
                formNode = node;
                formRevision = revision;
            }
        }
        if (!showRuntimeInspector)
        {
            return false;
        }

        if (form is null)
        {
            DrawLine(gui, text.T("Loading runtime hierarchy"), "runtime/inspector/status");
            return true;
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(4f).Padding(6f, 4f).Enter())
        {
            gui.ScrollY();
            TurianForms.ApplyStyle(gui);
            var context = formContext ??= new FormRenderContext { Translate = text.T };
            var id = $"runtime/inspector/{formNode!.Id:N}";
            var header = form.Sections[0];
            using (gui.Node(-1, ThemeTokens.Current.Scale(24f), $"{id}/header").ExpandWidth()
                       .Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f).Enter())
            {
                gui.ThemedIcon(Icons.SceneNode, ThemeTokens.Current.Text(12));
                gui.FormFieldEditor(header.EnabledField!, $"{id}/active", context);
                DrawName(gui, header.Fields[0], id);
            }
            gui.FormBody(header with { Fields = [.. header.Fields.Skip(1)] }, $"{id}/body", context);
            for (var index = 1; index < form.Sections.Count; index++)
            {
                var component = form.Sections[index];
                gui.Form(new FormModel(component.Target, [component]),
                    $"{id}/{((PlayRuntimeComponent)component.Target).Id:N}", context);
            }
            if (session.RuntimeError is { } error)
            {
                DrawLine(gui, error, "runtime/inspector/error");
            }
        }
        return true;
    }

    static void DrawName(Gui gui, FormField field, string id)
    {
        var name = (string?)field.GetValue() ?? "";
        var input = gui.TextInput(ref name, id: $"{id}/name").ExpandWidth().Padding(4);
        if (input.Submitted && gui.Pass == Pass.Pass2Render)
        {
            field.SetValue(name);
        }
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
                formNode = null;
                form = null;
                formContext = null;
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

}

namespace Gaya.TextEditor.Dap;

/// <summary>The threads of the stopped program and their frames; a click on a frame selects it and shows its source, and a thread
/// asks for its frames when it is opened.</summary>
/// <param name="controller">The debugging whose stack is shown.</param>
public sealed class CallStackPanel(DebugController controller) : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = DebugPanelIds.CallStack;

    readonly List<TreeItem> rows = [];
    readonly TreeViewState state = new();
    readonly HashSet<int> opened = [];
    IReadOnlyList<ThreadView> threads = [];
    int shownVersion = -1;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare();
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            if (rows.Count == 0)
            {
                return;
            }

            gui.TreeView(state, rows, OnClick, id: PanelId + "/tree");
        }
    }

    /// <summary>The text of a frame's row: the method and where it is.</summary>
    internal static string Label(DapStackFrame frame) => frame.Source is { } source
        ? $"{frame.Name}   {source.Name ?? Path.GetFileName(source.Path)}:{frame.Line}"
        : frame.Name;

    void Prepare()
    {
        if (shownVersion != controller.Version)
        {
            shownVersion = controller.Version;
            threads = controller.Threads;
            Rebuild();
        }

        foreach (var thread in threads.Where(static thread => thread.Frames is null))
        {
            if (!state.IsCollapsed(ThreadRow(thread.Id), 0))
            {
                controller.LoadFrames(thread.Id);
            }
        }
    }

    void Rebuild()
    {
        rows.Clear();
        if (threads.Count == 0)
        {
            opened.Clear();
            return;
        }

        var selected = controller.SelectedFrame;
        foreach (var thread in threads)
        {
            var id = ThreadRow(thread.Id);
            if (thread.IsCurrent && opened.Add(thread.Id))
            {
                state.SetExpanded(id, true);
            }

            var suffix = thread.IsCurrent ? "  (paused)" : string.Empty;
            rows.Add(new TreeItem(id, $"{thread.Name} #{thread.Id}{suffix}", 0, HasChildren: true));
            for (var index = 0; index < (thread.Frames?.Count ?? 0); index++)
            {
                var frame = thread.Frames![index];
                var frameId = $"{id}/f{index}";
                rows.Add(new TreeItem(frameId, Label(frame), 1, Tag: (thread.Id, frame)));
                if (thread.IsCurrent && selected is not null && frame.Id == selected.Id)
                {
                    state.SelectedId = frameId;
                }
            }
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button == MouseButton.Left && click.Item.Tag is ValueTuple<int, DapStackFrame> pick)
        {
            controller.SelectFrame(pick.Item1, pick.Item2);
        }
    }

    static string ThreadRow(int id) => $"{PanelId}/t{id}";
}

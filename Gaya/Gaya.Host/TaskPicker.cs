namespace Gaya.Host;

/// <summary>
/// The overlay of the task commands: while a lookup runs it keeps the frames coming, and once the tasks are known it
/// starts a default task or shows a box to pick one with a query field. Enter runs the highlighted task, the arrow keys
/// move the highlight and Escape closes the box.
/// </summary>
/// <param name="launcher">The state the box shows.</param>
/// <param name="shell">Brings the Tasks panel forward once a task started.</param>
/// <param name="localization">Translates the box's text; null leaves it in English.</param>
public sealed class TaskPicker(TaskLauncher launcher, IShellHost? shell, IShellLocalization? localization = null)
    : IChromeItem
{
    const string DialogId = "gaya.tasks.picker";
    const float DialogWidth = 560f;
    const float ListHeight = 280f;

    readonly List<TreeItem> rows = [];
    readonly TreeViewState list = new();
    IReadOnlyList<WorkspaceTask>? shown;
    bool focus;
    bool showPanel;
    int selected;

    string T(string source) => localization?.T(source) ?? source;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        if (launcher.IsLoading)
        {
            gui.RequestFrame();
        }

        // The lookup is taken in before either pass builds the box, so both passes see the same state.
        if (gui.Pass == Pass.Pass1Build && launcher.Update() is not null)
        {
            showPanel = true;
        }
        else if (gui.Pass == Pass.Pass2Render && showPanel)
        {
            showPanel = false;
            shell?.ShowPanel(TaskCommands.PanelId);
        }

        var open = launcher.IsOpen;
        if (!open)
        {
            focus = true;
            return;
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare();
        }

        gui.Dialog(ref open, T(L("Run Task")), () => Body(gui), id: DialogId)
            .Width(ThemeTokens.Current.Scale(DialogWidth));
        if (!open)
        {
            launcher.Close();
        }
    }

    void Prepare()
    {
        var items = launcher.Items;
        if (shown is not null && items.SequenceEqual(shown))
        {
            return;
        }

        shown = items;
        selected = 0;
        rows.Clear();
        for (var index = 0; index < items.Count; index++)
        {
            var task = items[index];
            rows.Add(new TreeItem($"{DialogId}/task{index}", $"{task.Label}  ({task.Group})", 0, Tag: task));
        }
    }

    void Body(Gui gui)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(theme.Scale(theme.Gap)).Enter())
        {
            var query = launcher.Query;
            var field = gui.TextInput(ref query, T(L("Type to filter the tasks")), grabFocus: focus,
                id: DialogId + "/query");
            field.Width(Size.Expand());
            launcher.Query = query;
            if (gui.Pass == Pass.Pass2Render)
            {
                focus = false;
                Keys(gui, field.Id, field.Submitted);
            }

            gui.Label(Status(), id: DialogId + "/status");
            var problems = launcher.Problems;
            for (var index = 0; index < problems.Count; index++)
            {
                gui.DrawText(problems[index], theme.Text(12), theme.Error, clip: true).ExpandWidth();
            }

            using (gui.Node(Size.Expand(), theme.Scale(ListHeight)).Enter())
            {
                list.SelectedId = selected < rows.Count ? rows[selected].Id : null;
                gui.TreeView(list, rows, OnClick, id: DialogId + "/list");
            }
        }
    }

    string Status() => launcher.IsLoading ? T(L("Looking for tasks…"))
        : launcher.Status.Length > 0 ? T(launcher.Status)
        : rows.Count == 0 ? T(L("No task matches.")) : string.Empty;

    void Keys(Gui gui, string fieldId, bool submitted)
    {
        if (!gui.HasFocus(fieldId))
        {
            return;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.Down) && selected < rows.Count - 1)
        {
            selected++;
        }
        else if (gui.Input.IsKeyPressed(KeyboardKey.Up) && selected > 0)
        {
            selected--;
        }
        else if (submitted && selected < rows.Count)
        {
            Run((WorkspaceTask)rows[selected].Tag!);
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button == MouseButton.Left && click.Item.Tag is WorkspaceTask task)
        {
            Run(task);
        }
    }

    void Run(WorkspaceTask task)
    {
        if (launcher.IsStale)
        {
            launcher.Close();
            return;
        }

        launcher.Choose(task);
        shell?.ShowPanel(TaskCommands.PanelId);
    }
}

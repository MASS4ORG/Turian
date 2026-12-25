using System.Numerics;

namespace Gaya.Host;

/// <summary>
/// The task selector at the right of the application bar: a Run or Stop button for the selected task and a drop-down that
/// lists the tasks of the workspace, with the problems of the task files above them and Edit Tasks as its last entry.
/// Choosing a task only selects it; the button runs it.
/// </summary>
/// <param name="selector">The tasks, the selection and what the buttons do.</param>
/// <param name="shell">Brings the Tasks panel forward once a task started.</param>
/// <param name="localization">Translates the selector's text; null leaves it in English.</param>
public sealed class TaskSelectorChrome(TaskSelector selector, IShellHost? shell, IShellLocalization? localization = null)
    : IChromeItem
{
    /// <summary>The chrome id the host registers the selector under.</summary>
    public const string ChromeId = "gaya.tasks.selector";

    /// <summary>The id of the selector's layout node; its children are <c>/run</c>, <c>/button</c> and <c>/edit</c>.</summary>
    public const string NodeId = "tasks/selector";

    const int MaxVisibleTasks = 10;

    readonly List<TreeItem> rows = [];
    readonly TreeViewState list = new();
    IReadOnlyList<WorkspaceTask>? shown;
    string[] problems = [];
    bool open;
    bool closeRequested;
    Vector2 popupPosition;

    static ThemeTokens Theme => ThemeTokens.Current;
    static float RowHeight => Theme.Scale(26);
    static float ButtonSize => Theme.Scale(24);
    static float MenuWidth => Theme.Scale(380);

    string T(string source) => localization?.T(source) ?? source;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        if (gui.Pass == Pass.Pass1Build)
        {
            selector.Update();
            problems = [.. selector.Problems];
            if (open)
            {
                Prepare();
            }
        }

        if (selector.IsLoading)
        {
            gui.RequestFrame();
        }
        else if (selector.IsSelectedRunning)
        {
            gui.RequestFrameIn(0.25);
        }

        using (gui.Node(-1, RowHeight, NodeId).Width(Size.FitContent()).Direction(Axis.Horizontal)
                   .Padding(8, 0).Gap(4).AlignContentY(0.5f).Enter())
        {
            RunButton(gui);
            SelectButton(gui);
        }

        closeRequested = false;
        gui.Popup(ref open, () => RenderMenu(gui), position: popupPosition).Width(MenuWidth).Height(MenuHeight());
        if (closeRequested)
        {
            open = false;
        }
    }

    float MenuHeight() =>
        (problems.Length + (rows.Count == 0 ? 1 : Math.Min(rows.Count, MaxVisibleTasks)) + 1) * RowHeight + Theme.Scale(30);

    void Prepare()
    {
        var items = selector.Tasks;
        if (!ReferenceEquals(shown, items))
        {
            shown = items;
            rows.Clear();
            for (var index = 0; index < items.Count; index++)
            {
                rows.Add(new TreeItem($"{NodeId}/task{index}", $"{items[index].Label}  ({items[index].Group})", 0,
                    Tag: items[index]));
            }
        }

        var selected = selector.Selected;
        list.SelectedId = rows.FirstOrDefault(row => row.Tag is WorkspaceTask task && task.Id == selected?.Id).Id;
    }

    void RunButton(Gui gui)
    {
        var running = selector.IsSelectedRunning;
        var enabled = running || selector.Selected is not null;
        using (gui.Node(ButtonSize, ButtonSize, NodeId + "/run").AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            var interaction = gui.GetInteractable();
            var hot = gui.Pass == Pass.Pass2Render && enabled && interaction.OnHover();
            if (hot)
            {
                gui.DrawBackgroundRect(Theme.Hover, 3f);
            }

            gui.Icon(gui.ResolveIcon(running ? Icons.PlayStop : Icons.PlayStart), Theme.Scale(13), null,
                enabled ? 1f : 0.4f);
            gui.Tooltip(gui.CurrentNode, running ? T(L("Stop the selected task")) : T(L("Run the selected task")),
                maxWidth: 400);
            if (!hot || !interaction.OnClick())
            {
                return;
            }

            if (running)
            {
                selector.StopSelected();
            }
            else if (selector.RunSelected() is not null)
            {
                shell?.ShowPanel(TaskCommands.PanelId);
            }
        }
    }

    void SelectButton(Gui gui)
    {
        var label = selector.Selected?.Label ?? T(L("Select Task"));
        using (gui.Node(-1, RowHeight, NodeId + "/button").Width(Size.FitContent()).Direction(Axis.Horizontal)
                   .Padding(8, 0).Gap(6).AlignContentY(0.5f).Enter())
        {
            var anchor = gui.CurrentNode.Rect;
            if (problems.Length > 0)
            {
                gui.Icon(gui.ResolveIcon(Icons.LogWarning), Theme.Text(11));
                gui.Tooltip(gui.CurrentNode, string.Join('\n', problems), maxWidth: 1000);
            }

            gui.DrawText(label, Theme.Text(12), centerInRect: false);
            gui.Icon(gui.ResolveIcon(Icons.CaretDown), Theme.Text(9), null, 0.7f);
            if (!Activated(gui))
            {
                return;
            }

            popupPosition = new Vector2(Math.Clamp(anchor.X, 0, Math.Max(0, gui.ScreenRect.W - MenuWidth)),
                anchor.Y + anchor.H);
            open = !open;
        }
    }

    void RenderMenu(Gui gui)
    {
        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            for (var index = 0; index < problems.Length; index++)
            {
                using (gui.Node(-1, RowHeight, $"{NodeId}/problem{index}").ExpandWidth().Padding(8, 0)
                           .AlignContentY(0.5f).Enter())
                {
                    gui.DrawText(problems[index], Theme.Text(12), Theme.Error, centerInRect: false, clip: true);
                    gui.Tooltip(gui.CurrentNode, problems[index], maxWidth: 1000);
                }
            }

            TaskList(gui);
            using (gui.Node(-1, Theme.Scale(6)).ExpandWidth().Enter())
            {
                gui.DrawBackgroundRect(Theme.Border);
            }

            EditRow(gui);
        }
    }

    void TaskList(Gui gui)
    {
        if (rows.Count == 0)
        {
            using (gui.Node(-1, RowHeight, $"{NodeId}/empty").ExpandWidth().Padding(8, 0).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(selector.IsLoading ? T(L("Looking for tasks…")) : T(L("No tasks in this workspace")),
                    Theme.Text(12), Theme.InkDim, centerInRect: false);
            }

            return;
        }

        using (gui.Node(Size.Expand(), Math.Min(rows.Count, MaxVisibleTasks) * RowHeight).Enter())
        {
            gui.TreeView(list, rows, OnClick, id: NodeId + "/list");
        }
    }

    void EditRow(Gui gui)
    {
        using (gui.Node(-1, RowHeight, NodeId + "/edit").ExpandWidth().Padding(8, 0).AlignContentY(0.5f).Enter())
        {
            var enabled = selector.CanEdit;
            gui.DrawText(T(L("Edit Tasks…")), Theme.Text(12), enabled ? Theme.Ink : Theme.InkDim, centerInRect: false);
            if (enabled && Activated(gui))
            {
                _ = selector.EditAsync();
                closeRequested = true;
            }
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button == MouseButton.Left && click.Item.Tag is WorkspaceTask task)
        {
            selector.Select(task.Id);
            closeRequested = true;
        }
    }

    static bool Activated(Gui gui)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return false;
        }

        var interaction = gui.GetInteractable();
        if (interaction.OnHover())
        {
            gui.DrawBackgroundRect(Theme.Hover, 2);
        }

        return interaction.OnClick();
    }
}

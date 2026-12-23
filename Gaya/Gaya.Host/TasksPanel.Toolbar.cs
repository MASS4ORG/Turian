using System.Globalization;

namespace Gaya.Host;

/// <summary>The row with a tab per run and, right aligned, the state of the shown one and its actions.</summary>
public sealed partial class TasksPanel
{
    const int MaxTabLabel = 28;

    void Toolbar(Gui gui)
    {
        var height = Theme.Scale(Theme.RowHeight + 4f);
        using (gui.Node(-1, height, PanelId + "/toolbar").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(Theme.Gap)).AlignContentY(0.5f).Enter())
        {
            gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(22f)));
            using (gui.Node().ExpandWidth().ExpandHeight().Enter())
            {
                gui.ClipContent();
                Tabs(gui);
            }

            Status(gui);
            Actions(gui);
        }
    }

    void Actions(Gui gui)
    {
        RunButtons(gui);
        OutputButtons(gui);
    }

    void RunButtons(Gui gui)
    {
        var running = shown is { IsRunning: true };
        if (ToolButton(gui, shown is null ? Icons.PlayStart : Icons.PlayRestart, T(L("Re-run")), "rerun",
                shown is not null))
        {
            runner.Rerun();
            gui.RequestFrame();
        }

        if (ToolButton(gui, Icons.PlayStop, T(L("Stop")), "stop", running))
        {
            shown?.Terminate();
        }
    }

    void OutputButtons(Gui gui)
    {
        if (ToolButton(gui, Icons.Clear, T(L("Clear")), "clear", shown is not null))
        {
            shown?.Clear();
            gui.RequestFrame();
        }

        if (ToolButton(gui, Icons.Add, T(L("Run Task…")), "run-task",
                commands?.CanExecute(TaskCommands.RunTask) == true))
        {
            commands?.Execute(TaskCommands.RunTask);
            gui.RequestFrame();
        }
    }

    void Tabs(Gui gui)
    {
        if (runs.Count == 0)
        {
            return;
        }

        var active = shown?.Definition.Id;
        gui.TabStrip(ref active, builder =>
        {
            foreach (var run in runs)
            {
                var id = run.Definition.Id;
                var label = run.Definition.Label;
                if (label.Length > MaxTabLabel)
                {
                    label = label[..MaxTabLabel] + "…";
                }

                var (icon, color) = run.ExitCode switch
                {
                    null => (Icons.PlayStart, Theme.Info),
                    0 when !run.WasTerminated => (Icons.Check, Theme.Success),
                    _ => (Icons.LogError, run.WasTerminated ? Theme.Warning : Theme.Error),
                };
                var title = Content.Row(Content.Build(() => TabIcon(gui, run, icon, color)), label).Labeled(label);
                builder.Tab(title, key: id, closable: !run.IsRunning, onClose: () =>
                {
                    runner.Remove(id);
                    gui.RequestFrame();
                });
            }
        }, id: PanelId + "/tabs");

        if (active is not null && active != shown?.Definition.Id && runner.Select(active))
        {
            gui.RequestFrame();
        }
    }

    // The state of the run, which turns into a button that runs the task again under the pointer.
    void TabIcon(Gui gui, TaskRun run, string icon, Color color)
    {
        var id = run.Definition.Id;
        var hot = hotTab == id;
        var side = Theme.Scale(16f);
        using (gui.Node(side, side, $"{PanelId}/tabs/{id}/rerun").AlignContent(0.5f, 0.5f).BlockInput().Enter())
        {
            var press = gui.GetInteractable();
            gui.Icon(gui.ResolveIcon(hot ? Icons.PlayRestart : icon), Theme.Scale(13f), hot ? Theme.Ink : color);
            gui.Tooltip(gui.CurrentNode, T(L("Rerun task")), id: $"{PanelId}/tabs/{id}/rerun/tip");
            if (gui.Pass != Pass.Pass2Render)
            {
                return;
            }

            if (press.OnHover() != hot)
            {
                nextHotTab = hot ? null : id;
                gui.RequestFrame();
            }

            if (press.OnClick())
            {
                runner.Start(run.Definition);
                gui.RequestFrame();
            }
        }
    }

    void Status(Gui gui)
    {
        var (text, color) = shown?.ExitCode switch
        {
            _ when openError is not null => (openError, Theme.Error),
            _ when shown is null => (string.Empty, Theme.InkDim),
            null => (T(L("Running…")), Theme.InkDim),
            _ when shown.WasTerminated => (T(L("Terminated")), Theme.Warning),
            0 => (T(L("Finished, exit code 0")), Theme.Success),
            var code => (string.Format(CultureInfo.CurrentCulture, T(L("Failed, exit code {0}")), code), Theme.Error),
        };

        if (text.Length > 0)
        {
            using (gui.Node(-1, -1, PanelId + "/status").ExpandHeight().AlignContentY(0.5f).Enter())
            {
                gui.DrawText(text, Theme.Text(12f), color, centerInRect: false);
            }
        }
    }

    static bool ToolButton(Gui gui, string icon, string label, string key, bool enabled)
    {
        var id = $"{PanelId}/{key}";
        var button = gui.Button(((Content)gui.ResolveIcon(icon)).Labeled(label), enabled, id: id);
        gui.Tooltip(button, label, id: id + "/tip");
        return button.Clicked;
    }
}

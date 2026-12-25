using System.Globalization;

namespace Gaya.Terminal;

/// <summary>A tab per terminal and, on the right, the exit state of the shown one with its actions.</summary>
sealed partial class TerminalPanel
{
    const int MaxTabLabel = 28;

    bool _shellsOpen;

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
            if (ToolButton(gui, Icons.Add, T(L("New Terminal")), "new", true))
            {
                Show(_service.OpenShell());
                gui.RequestFrame();
            }

            if (_service.Shells.Count > 1
                && ToolButton(gui, Icons.CaretDown, T(L("New Terminal with…")), "shells", true))
            {
                _shellsOpen = true;
                gui.RequestFrame();
            }

            if (ToolButton(gui, Icons.Clear, T(L("Clear")), "clear", _shown is not null))
            {
                TerminalView.Clear(gui, _shown!);
            }
        }

        gui.ContextMenu(ref _shellsOpen, menu =>
        {
            foreach (var shell in _service.Shells)
            {
                menu.Item(shell.Name, () =>
                {
                    Show(_service.OpenShell(shell));
                    gui.RequestFrame();
                });
            }
        }, id: PanelId + "/shellMenu");
    }

    void Show(TerminalTab? opened)
    {
        if (opened is not null)
        {
            _service.RequestFocus();
        }
    }

    void Tabs(Gui gui)
    {
        if (_service.Tabs.Count == 0)
        {
            return;
        }

        var tabs = _service.Tabs.ToArray();
        var active = _service.Active?.Key;
        var before = active;
        gui.TabStrip(ref active, builder =>
        {
            foreach (var tab in tabs)
            {
                var label = tab.Title;
                if (label.Length > MaxTabLabel)
                {
                    label = label[..MaxTabLabel] + "…";
                }

                var failed = tab.Session.ExitCode is not (null or 0);
                var title = gui.ResolveIcon(failed ? Icons.LogError : Icons.Terminal) is { } glyph
                    ? Content.Row(glyph with { Color = failed ? Theme.Error : Theme.InkDim }, label).Labeled(label)
                    : (Content)label;
                builder.Tab(title, key: tab.Key, closable: true, onClose: () =>
                {
                    _service.Close(tab);
                    gui.RequestFrame();
                });
            }
        }, id: PanelId + "/tabs");

        if (active is not null && active != before)
        {
            _service.Select(active);
            _service.RequestFocus();
            gui.RequestFrame();
        }
    }

    void Status(Gui gui)
    {
        if (_shown?.Session.ExitCode is not { } code)
        {
            return;
        }

        var text = code == 0
            ? T(L("Finished, exit code 0"))
            : string.Format(CultureInfo.CurrentCulture, T(L("Failed, exit code {0}")), code);
        using (gui.Node(-1, -1, PanelId + "/status").ExpandHeight().AlignContentY(0.5f).Enter())
        {
            gui.DrawText(text, Theme.Text(12f), code == 0 ? Theme.Success : Theme.Error, centerInRect: false);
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

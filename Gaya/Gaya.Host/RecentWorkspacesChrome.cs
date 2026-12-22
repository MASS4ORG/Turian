using System.Numerics;

namespace Gaya.Host;

/// <summary>
/// The workspace switcher after the menus: the open folder's name, and a list of the recent folders to open here or in
/// a new window, forget, or add to with Open Folder.
/// </summary>
public sealed class RecentWorkspacesChrome(
    IRecentWorkspaces recent,
    IWorkspaceContext workspace,
    IWorkspaceOpener opener,
    ICommandDispatcher commands,
    IShellLocalization? localization = null) : IChromeItem
{
    static ThemeTokens Theme => ThemeTokens.Current;
    static float RowHeight => Theme.Scale(26);
    static float MenuWidth => Theme.Scale(340);

    string[] frameFolders = [];
    bool open;
    Vector2 popupPosition;

    /// <summary>The name a folder is listed under: its last segment, or the whole path for a root.</summary>
    /// <param name="path">The folder.</param>
    /// <returns>The name to draw.</returns>
    public static string TitleOf(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Length > 0 ? name : path;
    }

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        RenderCurrent(gui);
        if (gui.Pass == Pass.Pass1Build && open)
        {
            frameFolders = [.. recent.Paths.Where(Directory.Exists)];
        }

        var close = false;
        gui.Popup(ref open, () => close = RenderMenu(gui), position: popupPosition)
            .Width(MenuWidth).Height((frameFolders.Length + 1) * RowHeight + Theme.Scale(22));
        if (close)
        {
            open = false;
        }
    }

    string T(string source) => localization?.T(source) ?? source;

    void RenderCurrent(Gui gui)
    {
        var label = workspace.RootPath is { } root ? TitleOf(root) : T(L("No folder"));
        using (gui.Node(-1, RowHeight, "workspace-switcher").Width(Size.FitContent())
                   .Direction(Axis.Horizontal).Padding(8, 0).Gap(6).AlignContentY(0.5f).Enter())
        {
            var anchor = gui.CurrentNode.Rect;
            gui.DrawText(label, Theme.Text(12), centerInRect: false);
            gui.Icon(gui.ResolveIcon(Icons.CaretDown), Theme.Text(9), null, 0.7f);
            if (gui.Pass != Pass.Pass2Render)
            {
                return;
            }

            var interaction = gui.GetInteractable();
            if (interaction.OnHover())
            {
                gui.DrawBackgroundRect(Theme.Hover, 2);
            }

            if (!interaction.OnClick())
            {
                return;
            }

            popupPosition = new Vector2(Math.Clamp(anchor.X, 0, Math.Max(0, gui.ScreenRect.W - MenuWidth)),
                anchor.Y + anchor.H);
            open = !open;
        }
    }

    bool RenderMenu(Gui gui)
    {
        var close = false;
        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            foreach (var folder in frameFolders)
            {
                close |= RenderFolderRow(gui, folder);
            }

            using (gui.Node(-1, Theme.Scale(6)).ExpandWidth().Enter())
            {
                gui.DrawBackgroundRect(Theme.Border);
            }

            using (gui.Node(-1, RowHeight, "workspace-switcher/open").ExpandWidth()
                       .Padding(8, 0).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(T(L("Open Folder…")), Theme.Text(12), Theme.Ink, centerInRect: false);
                if (Activated(gui))
                {
                    commands.Execute(ShellCommands.OpenFolder);
                    close = true;
                }
            }
        }

        return close;
    }

    bool RenderFolderRow(Gui gui, string folder)
    {
        var close = false;
        using (gui.Node(-1, RowHeight, $"workspace-switcher/{folder}").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(4).Enter())
        {
            var row = gui.CurrentNode;
            using (gui.Node(-1, RowHeight, $"workspace-switcher/{folder}/open").ExpandWidth()
                       .Direction(Axis.Horizontal).Gap(6).Padding(8, 0).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(TitleOf(folder), Theme.Text(12), Theme.Ink, centerInRect: false);
                if (Activated(gui))
                {
                    Switch(folder);
                    close = true;
                }
            }

            if (Action(gui, Icons.External, $"{row.Id}/new-window"))
            {
                opener.OpenInNewWindow(folder);
                close = true;
            }

            if (Action(gui, Icons.Close, $"{row.Id}/remove"))
            {
                recent.Remove(folder);
                close = true;
            }

            gui.Tooltip(row, folder, maxWidth: 1000);
        }

        return close;
    }

    void Switch(string folder)
    {
        var current = RecentWorkspacesSettings.Normalize(workspace.RootPath);
        if (!RecentWorkspacesSettings.PathComparer.Equals(folder, current))
        {
            opener.Open(folder);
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

    static bool Action(Gui gui, string icon, string id)
    {
        using (gui.Node(RowHeight, RowHeight, id).AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            gui.Icon(gui.ResolveIcon(icon), Theme.Text(11), null, 0.7f);
            return Activated(gui);
        }
    }
}

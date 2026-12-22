using System.Globalization;
using System.Numerics;

namespace Gaya.Host;

/// <summary>Opens diffs for the Git panels as document tabs and keeps the panel that asked in view.</summary>
/// <param name="model">The Git state the diffs come from.</param>
/// <param name="opener">Shows a comparison; null when the host has no document tabs.</param>
/// <param name="shell">Keeps the panel visible when the document brings its own dock layout; may be null.</param>
sealed class GitDiffTabs(GitModel model, IDiffOpener? opener, IShellHost? shell)
{
    /// <summary>Opens a diff.</summary>
    /// <param name="target">The versions to compare.</param>
    /// <param name="panelId">The panel that asked.</param>
    /// <param name="keep">Whether the tab stays when the next diff opens.</param>
    /// <returns>Why nothing opened, or null.</returns>
    public string? Open(GitDiffTarget target, string panelId, bool keep)
    {
        if (model.Compare(target) is not { } comparison)
        {
            return L("No repository is open.");
        }

        opener?.OpenDiff(comparison, keep);
        shell?.ShowPanel(panelId);
        return null;
    }
}

/// <summary>The menu of a split button: whether it is open, and where.</summary>
sealed class SplitMenu
{
    /// <summary>Whether the menu is open.</summary>
    public bool IsOpen;

    /// <summary>The screen position it opened at.</summary>
    public Vector2 Position;
}

/// <summary>Pieces every Git panel draws the same way.</summary>
static class GitPanelParts
{
    static readonly string[] SplitClasses = ["split"];

    static ThemeTokens Theme => ThemeTokens.Current;

    /// <summary>The icon of a change: a square holding a green plus, a yellow dot or a red minus.</summary>
    public static string IconOf(GitChangeKind kind) => kind switch
    {
        GitChangeKind.Added or GitChangeKind.Untracked or GitChangeKind.Copied => Icons.GitAdded,
        GitChangeKind.Deleted => Icons.GitDeleted,
        GitChangeKind.Renamed => Icons.GitRenamed,
        GitChangeKind.Conflicted => Icons.GitConflict,
        _ => Icons.GitModified,
    };

    /// <summary>Draws the added lines in green and the removed ones in red.</summary>
    public static void Lines(Gui gui, GitLines lines)
    {
        gui.DrawText(string.Create(CultureInfo.InvariantCulture, $"+{lines.Added}"), Theme.Text(11f),
            Theme.Status(StatusKind.Created).Color, centerInRect: false);
        gui.DrawText(string.Create(CultureInfo.InvariantCulture, $"−{lines.Removed}"), Theme.Text(11f),
            Theme.Status(StatusKind.Deleted).Color, centerInRect: false);
    }

    /// <summary>The tree column that shows changed lines.</summary>
    public static TreeViewColumn LinesColumn(Func<TreeItem, GitLines?> lines) => new("lines", (gui, item) =>
    {
        if (lines(item) is { } counted)
        {
            using (gui.Node().Direction(Axis.Horizontal).Gap(Theme.Scale(4f)).AlignContentY(0.5f).Enter())
            {
                Lines(gui, counted);
            }
        }
    })
    { Width = Theme.Scale(76f), Classes = ["end"] };

    /// <summary>A button with an arrow that opens a menu of its variants.</summary>
    /// <param name="gui">The GUI for this frame.</param>
    /// <param name="label">What the main part does.</param>
    /// <param name="id">The id; its parts end in <c>/run</c> and <c>/more</c>.</param>
    /// <param name="canRun">Whether the main part can be pressed.</param>
    /// <param name="canOpen">Whether the arrow can be pressed.</param>
    /// <param name="menu">The menu's state between frames.</param>
    /// <param name="build">Builds the menu.</param>
    /// <returns>True when the main part was pressed.</returns>
    public static bool Split(Gui gui, Content label, string id, bool canRun, bool canOpen, SplitMenu menu,
        Action<ContextMenuBuilder> build)
    {
        ButtonGroupItem[] items = [new(label, canRun, "run"), new(gui.ResolveIcon(Icons.CaretDown), canOpen, "more")];

        // As tall as the plain buttons beside it; the sheet of the workbench sets the padding of this class.
        gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(22f)));
        var group = gui.ButtonGroup(items, out var pressed, classes: SplitClasses, id: id);
        if (pressed == 1)
        {
            (menu.IsOpen, menu.Position) = (true, new Vector2(group.Rect.X, group.Rect.Y + group.Rect.H));
        }

        gui.ContextMenu(ref menu.IsOpen, build, menu.Position, id: id + "/menu");
        return pressed == 0;
    }
}

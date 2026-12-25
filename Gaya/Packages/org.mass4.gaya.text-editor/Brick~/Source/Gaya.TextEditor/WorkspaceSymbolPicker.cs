namespace Gaya.TextEditor;

/// <summary>
/// The Go to Symbol in Workspace box: a modal with a query field and the matching symbols below it. Enter opens the
/// highlighted match, the arrow keys move the highlight, Escape closes the box. Renders in the workbench overlay slot.
/// </summary>
/// <param name="search">The state of the box.</param>
public sealed class WorkspaceSymbolPicker(WorkspaceSymbolSearch search) : IChromeItem
{
    const float DialogWidth = 640f;
    const float ListHeight = 360f;

    readonly List<TreeItem> rows = [];
    readonly TreeViewState list = new();
    IReadOnlyList<WorkspaceSymbolItem>? shown;
    bool focus;
    int selected;

    /// <summary>Shows the box.</summary>
    public void Open()
    {
        search.Open();
        focus = true;
        selected = 0;
    }

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        var open = search.IsOpen;
        if (open)
        {
            if (gui.Pass == Pass.Pass1Build)
            {
                search.Update();
                Prepare();
            }

            var theme = ThemeTokens.Current;
            gui.Dialog(ref open, "Go to Symbol in Workspace", () => Body(gui), id: "gaya.text.symbols")
                .Width(theme.Scale(DialogWidth));
            if (!open && search.IsOpen)
            {
                search.Close();
            }
        }
    }

    void Prepare()
    {
        if (ReferenceEquals(shown, search.Results))
        {
            return;
        }

        shown = search.Results;
        selected = 0;
        rows.Clear();
        for (var index = 0; index < shown.Count; index++)
        {
            var item = shown[index];
            var where = item.Container.Length > 0 ? $"{item.Container} · {Path.GetFileName(item.Path)}"
                : Path.GetFileName(item.Path);
            rows.Add(new TreeItem($"symbol{index}", $"{item.Name}  ({item.Kind})  {where}", 0, Tag: item));
        }
    }

    void Body(Gui gui)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(theme.Scale(theme.Gap)).Enter())
        {
            var text = search.Query;
            var field = gui.TextInput(ref text, "Type the name of a symbol", grabFocus: focus,
                id: "gaya.text.symbols/query");
            field.Width(Size.Expand());
            search.Query = text;
            if (gui.Pass == Pass.Pass2Render)
            {
                focus = false;
                Keys(gui, field.Id, field.Submitted);
            }

            gui.Label(Status(), id: "gaya.text.symbols/status");
            using (gui.Node(Size.Expand(), theme.Scale(ListHeight)).Enter())
            {
                list.SelectedId = selected < rows.Count ? rows[selected].Id : null;
                gui.TreeView(list, rows, OnClick, id: "gaya.text.symbols/list");
            }
        }
    }

    string Status() =>
        search.Error is { } error ? error
        : !search.IsAvailable ? "No language server can search the workspace's symbols."
        : search.IsSearching ? "Searching..."
        : search.Query.Trim().Length == 0 ? "Type to search the symbols of the workspace."
        : search.Results.Count == 0 ? "No symbols match." : $"{search.Results.Count} matches";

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
            _ = search.ChooseAsync((WorkspaceSymbolItem)rows[selected].Tag!);
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button == MouseButton.Left && click.Item.Tag is WorkspaceSymbolItem item)
        {
            _ = search.ChooseAsync(item);
        }
    }
}

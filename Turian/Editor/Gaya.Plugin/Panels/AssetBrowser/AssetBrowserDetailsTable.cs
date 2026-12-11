namespace Gaya.Plugin.Turian;

/// <summary>A visible asset row whose filesystem metadata is read only when the table needs it.</summary>
sealed class AssetBrowserTableRow(AssetEntry entry, string name, string type,
    Func<(long? Size, long? Modified)> metadata)
{
    readonly Lazy<(long? Size, long? Modified)> values = new(metadata);

    public AssetEntry Entry { get; } = entry;
    public string Name { get; } = name;
    public string Type { get; } = type;
    public long? Size => values.Value.Size;
    public long? Modified => values.Value.Modified;
}

static class AssetBrowserDetailsTable
{
    /// <summary>The details table's columns, headed in the shell's current language.</summary>
    public static TableColumns<AssetBrowserTableRow> CreateColumns(AssetBrowserPanel? panel, StudioLocalization localization) => new(
    [
        TableColumn<AssetBrowserTableRow>.Of(localization.T("Name"), static row => row.Name, id: "name",
            width: TableLength.Star(), comparer: StringComparer.OrdinalIgnoreCase,
            renderer: new NameRenderer(panel)),
        TableColumn<AssetBrowserTableRow>.Of(localization.T("Type"), static row => row.Type, id: "type",
            width: TableLength.Pixels(120), comparer: StringComparer.OrdinalIgnoreCase),
        TableColumn<AssetBrowserTableRow>.Of(localization.T("Size"), static row => row.Size, id: "size",
            width: TableLength.Pixels(100), classes: ["end"], comparer: Comparer<long?>.Default,
            renderer: new SizeRenderer(panel)),
        TableColumn<AssetBrowserTableRow>.Of(localization.T("Modified"), static row => row.Modified, id: "modified",
            width: TableLength.Pixels(150), comparer: Comparer<long?>.Default, renderer: new ModifiedRenderer(panel)),
    ]);

    public static TableOptions<AssetBrowserTableRow> CreateOptions(AssetBrowserPanel panel) => new()
    {
        Selection = TableSelectionMode.Multiple,
        RowActivated = row => panel.Activate(row.Item.Entry),
        RowMenu = (menu, row) => panel.BuildDetailsContextMenu(menu, row.Item.Entry),
    };

    public static TableSnapshot RestoreSnapshot(AssetBrowserTableSnapshot snapshot) => new(
        [.. snapshot.Columns.Select(static column => new TableColumnSetting(column.Id, column.Visible,
            column.WidthKind is { } kind ? Length(kind, column.WidthValue) : null))],
        [.. snapshot.Sort.Select(static sort => (sort.Id, sort.Direction))]);

    public static AssetBrowserTableSnapshot SaveSnapshot(TableSnapshot snapshot) => new()
    {
        Columns = [.. snapshot.Columns.Select(static column => new AssetBrowserTableColumn(column.Id,
            column.Visible, column.Width?.Kind, column.Width?.Value ?? 0f))],
        Sort = [.. snapshot.Sort.Select(static sort => new AssetBrowserTableSort(sort.Id, sort.Direction))],
    };

    static TableLength Length(TableLengthKind kind, float value) => kind switch
    {
        TableLengthKind.Pixels => TableLength.Pixels(value),
        TableLengthKind.Star => TableLength.Star(value),
        _ => TableLength.Auto,
    };

    sealed class NameRenderer(AssetBrowserPanel? panel) : ITableCellRenderer<AssetBrowserTableRow, string>
    {
        public void Render(Gui gui, in TableCellContext<AssetBrowserTableRow, string> cell)
        {
            panel?.TrackDetailsRow(gui, cell.Item.Entry, cell.Column.Id);
            if (panel is null)
            {
                gui.DrawText(cell.Value, cell.FontSize, centerInRect: false);
                return;
            }

            panel.RenderDetailsNameCell(gui, cell.Item);
        }
    }

    sealed class SizeRenderer(AssetBrowserPanel? panel) : ITableCellRenderer<AssetBrowserTableRow, long?>
    {
        public void Render(Gui gui, in TableCellContext<AssetBrowserTableRow, long?> cell)
        {
            panel?.TrackDetailsRow(gui, cell.Item.Entry, cell.Column.Id);
            gui.DrawText(cell.Value is { } value ? value.ToString("N0", CultureInfo.CurrentCulture) : "—",
                cell.FontSize, centerInRect: false);
        }
    }

    sealed class ModifiedRenderer(AssetBrowserPanel? panel) : ITableCellRenderer<AssetBrowserTableRow, long?>
    {
        public void Render(Gui gui, in TableCellContext<AssetBrowserTableRow, long?> cell)
        {
            panel?.TrackDetailsRow(gui, cell.Item.Entry, cell.Column.Id);
            var text = cell.Value is { } value
                ? new DateTime(value, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                : "—";
            gui.DrawText(text, cell.FontSize, centerInRect: false);
        }
    }
}

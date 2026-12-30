using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using Guinevere;

namespace Turian.BuildInsights.Studio;

public sealed partial class BuildInsightsPanel
{
    const string tableBodyId = "table/body";
    const float folderFrom = 330f;
    const string allTypes = "All types";
    const string allPackages = "All packages";

    readonly TableState tableState = new();
    readonly ListTableSource<AssetRow> source = new([], static row => row.Key.ToString("D"));
    TableColumns<AssetRow> columns;
    TableColumns<AssetRow> columnsWithPackage;
    TableOptions options;

    string search = string.Empty;
    string? typeFilter;
    string? packageFilter;
    (BuildReport? Report, string Search, string? Type, string? Package) projected;
    IReadOnlyList<AssetRow> visible = [];
    int selectionVersion;
    bool scrollToSelection;
    float split = 0.6f;

    [MemberNotNull(nameof(columns), nameof(columnsWithPackage), nameof(options))]
    void InitializeTable()
    {
        var name = TableColumn<AssetRow>.Of("Name", static row => row.Name, id: "name", width: TableLength.Star(),
            comparer: StringComparer.OrdinalIgnoreCase, renderer: new NameCell());
        var type = TableColumn<AssetRow>.Of("Type", static row => row.Type, id: "type", width: TableLength.Pixels(84),
            comparer: StringComparer.OrdinalIgnoreCase);
        var package = TableColumn<AssetRow>.Of("Package", static row => string.Join(", ", row.Packages), id: "package",
            width: TableLength.Pixels(84), comparer: StringComparer.OrdinalIgnoreCase);
        var size = TableColumn<AssetRow>.Of("Size", static row => new StoredSize(row.Stored), id: "size",
            width: TableLength.Pixels(72), classes: ["end"]);
        var share = TableColumn<AssetRow>.Of("% of build", row => new Share(row.Stored, report?.TotalStored ?? 0),
            id: "share", width: TableLength.Pixels(72), classes: ["end"]);
        columns = new TableColumns<AssetRow>([name, type, size, share]);
        columnsWithPackage = new TableColumns<AssetRow>([name, type, package, size, share]);
        options = new TableOptions
        {
            Selection = TableSelectionMode.Single,
            EmptyText = "No assets match the search and filters.",
        };
        tableState.SortBy(source, [new TableSort(size, TableSortDirection.Descending)]);
    }

    void Assets(Gui gui)
    {
        Filters(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Project();
        }

        using (gui.Node(-1, -1, "buildInsights/split").Expand().Direction(Axis.Horizontal).Enter())
        {
            using (gui.Node(-1, -1, "buildInsights/list").Width(Size.Percentage(split)).ExpandHeight().Enter())
            {
                Table(gui);
            }

            gui.Splitter(ref split, Axis.Horizontal, min: 0.3f, id: "buildInsights/splitter");
            using (gui.Node(-1, -1, "buildInsights/details").Expand().Enter())
            {
                Details(gui);
            }
        }
    }

    void Filters(Gui gui)
    {
        using (gui.Node(-1, Theme.Scale(30f), "buildInsights/filters").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(6f)).AlignContentY(0.5f).Enter())
        {
            gui.TextInput(ref search, placeholder: "Search assets", id: "buildInsights/search").ExpandWidth();
            Filter(gui, "buildInsights/type-filter", ref typeFilter, allTypes,
                report!.Rows.Select(static r => r.Type));
            if (manifest!.Packages.Count > 1)
            {
                Filter(gui, "buildInsights/package-filter", ref packageFilter, allPackages,
                    manifest.Packages.Select(static p => p.PackageId));
            }
        }
    }

    static void Filter(Gui gui, string id, ref string? value, string all, IEnumerable<string> values)
    {
        string[] names = [all, .. values.Distinct().Order(StringComparer.Ordinal)];
        var index = value is null ? 0 : Math.Max(0, Array.IndexOf(names, value));
        var previous = index;
        Content[] labels = [.. names.Select(static n => (Content)n)];
        gui.Dropdown(labels, ref index, maxVisibleItems: 10, id: id).Width(Theme.Scale(130f));
        if (index != previous)
        {
            value = index == 0 ? null : names[index];
        }
    }

    void Project()
    {
        var key = (report, search, typeFilter, packageFilter);
        if (projected == key)
        {
            return;
        }

        projected = key;
        visible = [.. report!.Rows.Where(Matches)];
        source.Replace(visible);
    }

    bool Matches(AssetRow row) =>
        (typeFilter is null || row.Type == typeFilter)
        && (packageFilter is null || row.Packages.Contains(packageFilter))
        && (search.Length == 0 || $"{row.Folder}/{row.Name}".Contains(search, StringComparison.OrdinalIgnoreCase));

    void Table(Gui gui)
    {
        gui.Table(tableState, source, manifest!.Packages.Count > 1 ? columnsWithPackage : columns, options,
            id: "buildInsights/assets");
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (tableState.Selection.Version != selectionVersion)
        {
            selectionVersion = tableState.Selection.Version;
            var clicked = tableState.Selection.ToArray();
            if (clicked.Length == 1 && Guid.TryParse(clicked[0].Key, out var key))
            {
                pending = () => Select(key);
            }
        }

        if (scrollToSelection)
        {
            ScrollToSelection(gui);
        }
    }

    // The table only builds the rows in view, so the position is worked out from the height of any built row.
    void ScrollToSelection(Gui gui)
    {
        if (selected is not { } key || source.IndexOf(new RowIdentity(key.ToString("D"))) is not (>= 0 and var index))
        {
            scrollToSelection = false;
            return;
        }

        var body = Find(gui.CurrentNode, tableBodyId);
        var row = body is null ? null : FindRow(body);
        if (body is null || row is null || row.Rect.H <= 0f || body.Rect.H <= 0f)
        {
            return;
        }

        scrollToSelection = false;
        var offset = gui.GetScrollState(tableBodyId)?.ScrollOffset.Y ?? 0f;
        var top = index * row.Rect.H;
        if (top < offset || top + row.Rect.H > offset + body.Rect.H)
        {
            var target = Math.Max(0f, top - (body.Rect.H - row.Rect.H) / 2f);
            gui.ScrollBy(tableBodyId, new Vector2(0f, target - offset));
        }
    }

    static LayoutNode? Find(LayoutNode node, string id) => node.Id == id
        ? node
        : node.Children.Select(child => Find(child, id)).FirstOrDefault(static found => found is not null);

    static LayoutNode? FindRow(LayoutNode body) =>
        body.Children.FirstOrDefault(static n => n.Id.StartsWith("table/row", StringComparison.Ordinal))
        ?? body.Children.Select(FindRow).FirstOrDefault(static found => found is not null);

    void ResetFilters()
    {
        search = string.Empty;
        typeFilter = null;
        packageFilter = null;
    }

    void ShowAssets(string? type)
    {
        ResetFilters();
        typeFilter = type;
        tab = assetsTab;
    }

    void ShowAsset(Guid key)
    {
        tab = assetsTab;
        Select(key);
        scrollToSelection = true;
    }

    // Selecting a file the filters hide clears them, so the list always shows what the details describe.
    void Select(Guid key)
    {
        if (report?.Find(key) is not { } row || selected == key)
        {
            return;
        }

        if (selected is { } previous)
        {
            back.Push(previous);
        }

        selected = key;
        if (!Matches(row))
        {
            ResetFilters();
        }

        SyncSelection();
    }

    void GoBack()
    {
        if (!back.TryPop(out var key))
        {
            return;
        }

        selected = key;
        if (report?.Find(key) is { } row && !Matches(row))
        {
            ResetFilters();
        }

        SyncSelection();
        scrollToSelection = true;
    }

    void SyncSelection()
    {
        if (selected is { } key)
        {
            tableState.Selection.Select(new RowIdentity(key.ToString("D")));
        }
        else
        {
            tableState.Selection.Clear();
        }

        selectionVersion = tableState.Selection.Version;
    }

    sealed class NameCell : ITableCellRenderer<AssetRow, string>
    {
        public void Render(Gui gui, in TableCellContext<AssetRow, string> cell)
        {
            var row = cell.Item;
            var name = row.Parts > 0 ? $"{row.Name}  +{row.Parts} {(row.Parts == 1 ? "part" : "parts")}" : row.Name;
            using (gui.Node().Expand().Direction(Axis.Horizontal).Gap(Theme.Scale(6f)).AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                gui.DrawText(name, cell.FontSize, Theme.Ink, centerInRect: false);
                // A narrow column keeps the name readable; the details show the folder.
                if (cell.Width >= Theme.Scale(folderFrom))
                {
                    gui.DrawText(row.Folder, cell.FontSize, cell.State.Selection.IsSelected(cell.Identity) ? Theme.Ink : Theme.InkFaint,
                        centerInRect: false);
                }
            }
        }
    }

    readonly record struct StoredSize(long Value) : IComparable<StoredSize>
    {
        public int CompareTo(StoredSize other) => Value.CompareTo(other.Value);

        public override string ToString() => Bytes(Value);
    }

    readonly record struct Share(long Value, long Total) : IComparable<Share>
    {
        public int CompareTo(Share other) => Value.CompareTo(other.Value);

        public override string ToString() => Total <= 0
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"{100d * Value / Total:0.0} %");
    }
}

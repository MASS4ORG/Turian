using System.Text.Json;
using Gaya.Sdk;
using Guinevere;
using Turian.Editor.Core;
using Turian.Engine.Core;
using GuiColor = Guinevere.Color;

namespace Turian.BuildInsights.Studio;

/// <summary>Shows a read-only build report and lets the user inspect manifest assets and their references.</summary>
[PublicAPI]
public sealed partial class BuildInsightsPanel : IPanel
{
    static readonly string[] scopes = ["All", "Largest", "Untracked", "Duplicates", "Broken refs", "Project only"];
    static readonly Content[] scopeOptions = [.. scopes];
    const string openManifestId = "buildInsights/open-manifest";
    const string jumpToAssetId = "buildInsights/jump-to-asset";
    readonly SettingsService settings;
    readonly IFileDialogService dialogs;
    readonly Action<Guid> revealAsset;
    readonly Action? managePackages;
    readonly TableState tableState = new();
    readonly TableColumns<AssetRow> columns;
    readonly TableOptions<AssetRow> tableOptions;
    string? manifestPath;
    string? projectPath;
    string? error;
    string filter = string.Empty;
    string scope = "All";
    int neighborhoodDepth = 1;
    bool showAllRoots;
    bool showReportDetails;
    bool showMetadata;
    bool showDependencies;
    BuildManifest? manifest;
    BuildInsightReportData? report;
    BuildInsightGraph? graph;
    AssetDependencyNeighborhood? neighborhood;
    BuildManifestAsset? selected;
    ListTableSource<AssetRow> source = new([], static row => row.Asset.Id.ToString("D"));
    string? projectionKey;
    string? sourceKey;
    List<AssetRow>? cachedRows;
    string? queuedManifestPath;
    string? queuedManifestProject;

    /// <summary>Creates the panel with project settings, a manifest picker, and stable asset navigation.</summary>
    /// <param name="settings">Provides the current project and its Output folder.</param>
    /// <param name="dialogs">Opens a build manifest file.</param>
    /// <param name="revealAsset">Navigates to a live project asset by its manifest asset ID.</param>
    /// <param name="managePackages">Opens package configuration when available.</param>
    public BuildInsightsPanel(SettingsService settings, IFileDialogService dialogs, Action<Guid> revealAsset,
        Action? managePackages = null)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        this.revealAsset = revealAsset ?? throw new ArgumentNullException(nameof(revealAsset));
        this.managePackages = managePackages;
        columns = new TableColumns<AssetRow>(
        [
            TableColumn<AssetRow>.Of("Asset", static row => AssetName(row.Asset), id: "asset",
                width: TableLength.Star(), comparer: StringComparer.OrdinalIgnoreCase),
            TableColumn<AssetRow>.Of("Type", static row => ShortType(row.Asset.AssetType), id: "type",
                width: TableLength.Pixels(110), comparer: StringComparer.OrdinalIgnoreCase),
            TableColumn<AssetRow>.Of("Reason", static row => Reason(row.Asset), id: "reason",
                width: TableLength.Pixels(120), comparer: StringComparer.OrdinalIgnoreCase),
            TableColumn<AssetRow>.Of("Stored size", static row => new StoredSize(row.Asset.PackagedBytes,
                    row.Asset.Packages.Count > 0), id: "size",
                width: TableLength.Pixels(110), comparer: Comparer<StoredSize>.Default),
        ]);
        tableOptions = new TableOptions<AssetRow>
        {
            Selection = TableSelectionMode.Single,
            RowActivated = row => Select(row.Item.Asset.Id),
        };
    }

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        var activeProject = settings.Settings?.ProjectAbsoluteDir;
        if (!string.Equals(projectPath, activeProject, StringComparison.Ordinal))
        {
            projectPath = activeProject;
            manifestPath = null;
            manifest = null;
            report = null;
            graph = null;
            neighborhood = null;
            selected = null;
            error = null;
            projectionKey = null;
            sourceKey = null;
            cachedRows = null;
        }

        if (gui.Pass == Pass.Pass1Build && queuedManifestPath is { } queuedPath)
        {
            var queuedProject = queuedManifestProject;
            queuedManifestPath = null;
            queuedManifestProject = null;
            if (string.Equals(queuedProject, projectPath, StringComparison.Ordinal))
            {
                LoadManifest(queuedPath);
            }
        }

        if (gui.Pass == Pass.Pass1Build && selected is not null && gui.Input.IsKeyPressed(KeyboardKey.Escape))
        {
            CloseInspector();
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(6f).Padding(8f).Enter())
        {
            Header(gui);
            if (error is not null)
            {
                Line(gui, error, ThemeTokens.Current.Error);
            }

            if (report is null || manifest is null || graph is null)
            {
                Line(gui, "Open a build manifest to inspect package sizes, inclusion reasons, and asset references.",
                    ThemeTokens.Current.InkDim);
                return;
            }

            if (selected is not null)
            {
                Inspector(gui);
            }
            else
            {
                Summary(gui, report);
                Filters(gui);
                ReportDetails(gui, report);
                Assets(gui);
            }
        }
    }

    void Header(Gui gui)
    {
        using (gui.Node(-1, ThemeTokens.Current.Scale(32f), "buildInsights/header").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText("Build Insights", ThemeTokens.Current.Text(15f), ThemeTokens.Current.Ink,
                centerInRect: false);
            using (gui.Node().Expand().Enter()) { }
            if (managePackages is not null && gui.Button("Manage packages", id: "buildInsights/manage-packages").Clicked)
            {
                managePackages();
            }
            if (gui.Button("Open manifest", id: openManifestId).Clicked)
            {
                OpenManifest();
            }
        }
    }

    void Summary(Gui gui, BuildInsightReportData data)
    {
        var value = data.Summary;
        using (gui.Node(-1, ThemeTokens.Current.Scale(44f), "buildInsights/summary").ExpandWidth()
                   .Direction(Axis.Vertical).Enter())
        {
            Line(gui, $"{value.AssetCount:N0} shipped {(value.AssetCount == 1 ? "asset" : "assets")} · " +
                $"{value.PackageCount:N0} OAP {(value.PackageCount == 1 ? "file" : "files")} · " +
                $"{Bytes(value.PackageFileBytes)} on disk", ThemeTokens.Current.Ink);
            Line(gui, $"{Path.GetFileName(manifestPath)} · {data.Findings.Count:N0} " +
                (data.Findings.Count == 1 ? "finding" : "findings"), ThemeTokens.Current.InkDim);
        }
    }

    void Filters(Gui gui)
    {
        using (gui.Node(-1, ThemeTokens.Current.Scale(32f), "buildInsights/filters").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f).Enter())
        {
            gui.TextInput(ref filter, placeholder: "Search assets", id: "buildInsights/filter").ExpandWidth();
            var index = Array.IndexOf(scopes, scope);
            var previous = index;
            gui.Dropdown(scopeOptions, ref index, id: "buildInsights/scope").Width(ThemeTokens.Current.Scale(118f));
            if (index != previous)
            {
                scope = scopes[index];
                projectionKey = null;
            }
            if (gui.Button(showReportDetails ? "Hide build summary" : "Build summary",
                    id: "buildInsights/report-details").Clicked)
            {
                showReportDetails = !showReportDetails;
            }
        }
    }

    void ReportDetails(Gui gui, BuildInsightReportData data)
    {
        if (!showReportDetails)
        {
            return;
        }

        using (gui.Node(-1, ThemeTokens.Current.Scale(150f), "buildInsights/report-details/content")
                   .ExpandWidth().Direction(Axis.Vertical).Gap(2f).Padding(4f).Enter())
        {
            gui.ScrollY();
            if (data.Categories.Count > 0) { Line(gui, "Categories", ThemeTokens.Current.Ink); }
            foreach (var category in data.Categories)
            {
                Line(gui, $"{category.AssetType} · {category.AssetCount:N0} assets · " +
                    $"{Bytes(category.RawBytes)} raw / {Bytes(category.PackagedBytes)} packaged",
                    ThemeTokens.Current.InkDim);
            }

            if (data.PackageRollups.Count > 0) { Line(gui, "Packages", ThemeTokens.Current.Ink); }
            foreach (var package in data.PackageRollups)
            {
                Line(gui, $"{package.PackageId} · {package.MatchedAssetCount:N0} assets · " +
                    $"{Bytes(package.PackageFileBytes)} · {package.FileName}", ThemeTokens.Current.InkDim);
            }

            if (data.Findings.Count > 0) { Line(gui, "Findings", ThemeTokens.Current.Ink); }
            foreach (var finding in data.Findings)
            {
                var path = finding.ProjectRelativePath is { Length: > 0 } relativePath ? $" · {relativePath}" : string.Empty;
                Line(gui, $"{finding.Severity} · {finding.RuleId} {finding.Code}{path}", ThemeTokens.Current.InkDim);
            }
        }
    }

    void Assets(Gui gui)
    {
        var rows = ProjectRows();
        if (rows.Count == 0)
        {
            Line(gui, "No assets match the current filters.", ThemeTokens.Current.InkDim);
            return;
        }

        var key = $"{scope}\n{filter}\n{manifest!.Assets.Count}";
        if (!string.Equals(sourceKey, key, StringComparison.Ordinal))
        {
            sourceKey = key;
            source = new ListTableSource<AssetRow>(rows, static row => row.Asset.Id.ToString("D"));
        }

        var table = gui.Table(tableState, source, columns, tableOptions, id: "buildInsights/assets");
        if (table.Changed && tableState.Selection.Current is { } current
            && Guid.TryParse(current.Key, out var id))
        {
            Select(id);
        }
    }

    void Inspector(Gui gui)
    {
        if (selected is null || graph is null)
        {
            return;
        }

        using (gui.Node(-1, ThemeTokens.Current.Scale(30f)).ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(6f).AlignContentY(0.5f).Enter())
        {
            if (gui.Button("Back to assets", id: "buildInsights/close").Clicked)
            {
                CloseInspector();
                return;
            }
            if (gui.Button("Reveal in Assets", id: jumpToAssetId).Clicked)
            {
                revealAsset(selected.Id);
            }
        }

        using (gui.Node(-1, -1, "buildInsights/inspector").Expand().Direction(Axis.Vertical).Gap(4f)
                   .Padding(4f, 6f).Enter())
        {
            gui.ScrollY();
            using (gui.Node(-1, ThemeTokens.Current.Scale(26f)).ExpandWidth().AlignContentY(0.5f).Enter())
            {
                gui.DrawText(AssetName(selected), ThemeTokens.Current.Text(14f), ThemeTokens.Current.Ink, centerInRect: false);
            }
            Line(gui, $"{ShortType(selected.AssetType)} · {Reason(selected)}", ThemeTokens.Current.InkDim);
            if (selected.Packages.Count > 0)
            {
                Line(gui, $"Stored {Bytes(selected.PackagedBytes)} · raw {Bytes(selected.RawBytes)}", ThemeTokens.Current.InkDim);
                Line(gui, $"Packages · {string.Join(", ", selected.Packages)}", ThemeTokens.Current.InkDim);
            }

            using (gui.Node(-1, ThemeTokens.Current.Scale(28f)).ExpandWidth()
                       .Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f).Enter())
            {
                if (gui.Button(showMetadata ? "Hide metadata" : "Show metadata", id: "buildInsights/metadata").Clicked)
                {
                    showMetadata = !showMetadata;
                }
                if (gui.Button(showDependencies ? "Hide references" : "Show references", id: "buildInsights/references").Clicked)
                {
                    showDependencies = !showDependencies;
                }
            }
            if (showMetadata)
            {
                Line(gui, $"Asset ID: {selected.Id:D}", ThemeTokens.Current.InkDim);
                if (selected.SourceGuid != Guid.Empty && selected.SourceGuid != selected.Id)
                {
                    Line(gui, $"Source ID: {selected.SourceGuid:D}", ThemeTokens.Current.InkDim);
                }
                if (selected.Packages.Count > 0 && !string.IsNullOrEmpty(selected.CompressionMethod))
                {
                    Line(gui, $"{selected.CompressionMethod} · {(selected.Encrypted ? "encrypted" : "not encrypted")}",
                        ThemeTokens.Current.InkDim);
                }
            }
            if (showDependencies)
            {
                Witness(gui);
                Roots(gui);
                Neighborhood(gui, up: true, "Callers");
                Neighborhood(gui, up: false, "Callees");
            }
        }
    }

    void Witness(Gui gui)
    {
        var witness = selected!.WitnessPath;
        if (witness.Count == 0)
        {
            Line(gui, "Witness: no recorded root path.", ThemeTokens.Current.InkDim);
            return;
        }

        using (gui.Node(-1, ThemeTokens.Current.Scale(26f), "buildInsights/witness").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(4f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText("Witness:", ThemeTokens.Current.Text(11f), ThemeTokens.Current.InkDim,
                centerInRect: false);
            for (var index = 0; index < witness.Count; index++)
            {
                var id = witness[index];
                if (index > 0)
                {
                    gui.DrawText("›", ThemeTokens.Current.Text(11f), ThemeTokens.Current.InkDim);
                }

                if (graph!.Find(id) is { } asset && gui.Button(asset.ProjectRelativePath,
                        id: $"buildInsights/witness/{id:D}").Clicked)
                {
                    Select(id);
                }
            }
        }
    }

    void Roots(Gui gui)
    {
        if (gui.Button(showAllRoots ? "Hide all roots" : "Show all roots", id: "buildInsights/all-roots").Clicked)
        {
            showAllRoots = !showAllRoots;
        }

        if (showAllRoots)
        {
            foreach (var root in graph!.RootsFor(selected!.Id))
            {
                AssetLink(gui, root, "root");
            }
        }
    }

    void Neighborhood(Gui gui, bool up, string title)
    {
        using (gui.Node(-1, ThemeTokens.Current.Scale(28f), $"buildInsights/{title.ToLowerInvariant()}")
                   .ExpandWidth().Direction(Axis.Horizontal).Gap(5f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText(title, ThemeTokens.Current.Text(11f), ThemeTokens.Current.InkDim, centerInRect: false);
            if (gui.Button("1 hop", id: $"buildInsights/{title}/depth/1").Clicked) { neighborhoodDepth = 1; }
            if (gui.Button("2 hops", id: $"buildInsights/{title}/depth/2").Clicked) { neighborhoodDepth = 2; }
        }

        var ids = neighborhood!.Find(selected!.Id, up, neighborhoodDepth);
        foreach (var id in ids)
        {
            if (graph!.Find(id) is { } asset)
            {
                AssetLink(gui, asset, title.ToLowerInvariant());
            }
        }
    }

    void AssetLink(Gui gui, BuildManifestAsset asset, string section)
    {
        if (gui.Button($"{asset.ProjectRelativePath}  ·  {Bytes(asset.PackagedBytes)}",
                id: $"buildInsights/{section}/{asset.Id:D}").Clicked)
        {
            Select(asset.Id);
        }
    }

    void OpenManifest()
    {
        var start = settings.Settings is { } project ? Path.Combine(project.ProjectAbsoluteDir, "Output") : null;
        dialogs.Show(new FileDialogRequest
        {
            Mode = FileDialogMode.OpenFile,
            Title = "Open Build Manifest",
            StartPath = start,
            Filters = [FileDialogFilter.Of("Build manifest", ".json")],
            OnComplete = path =>
            {
                queuedManifestPath = path;
                queuedManifestProject = projectPath;
            },
        });
    }

    void LoadManifest(string? path)
    {
        if (path is null)
        {
            return;
        }

        manifestPath = path;
        selected = null;
        error = null;
        projectionKey = null;
        sourceKey = null;
        cachedRows = null;
        try
        {
            var loaded = BuildManifest.Load(path);
            var loadedReport = BuildInsightReport.Create(loaded, path);
            var loadedGraph = new BuildInsightGraph(loaded);
            var loadedNeighborhood = new AssetDependencyNeighborhood(loaded);
            manifest = loaded;
            report = loadedReport;
            graph = loadedGraph;
            neighborhood = loadedNeighborhood;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            manifest = null;
            report = null;
            graph = null;
            neighborhood = null;
            error = "Could not load this build manifest. Choose a valid manifest and try again.";
        }
    }

    void Select(Guid id)
    {
        selected = graph?.Find(id);
    }

    void CloseInspector()
    {
        selected = null;
        tableState.Selection.Clear();
        showMetadata = false;
        showDependencies = false;
        showAllRoots = false;
    }

    static void Line(Gui gui, string text, GuiColor color)
    {
        using (gui.Node(-1, ThemeTokens.Current.Scale(22f), $"buildInsights/line/{text}").ExpandWidth()
                   .AlignContentY(0.5f).Enter())
        {
            gui.DrawText(text, ThemeTokens.Current.Text(11f), color, centerInRect: false);
        }
    }
}

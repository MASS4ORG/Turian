using System.Text.Json;
using Gaya.Sdk;
using Guinevere;
using Turian.Editor.Core;
using Turian.Engine.Core;
using GuiColor = Guinevere.Color;

namespace Turian.BuildInsights.Studio;

/// <summary>Shows a read-only build report and lets the user inspect manifest assets and their references.</summary>
[PublicAPI]
public sealed class BuildInsightsPanel : IPanel
{
    const string openManifestId = "buildInsights/open-manifest";
    const string jumpToAssetId = "buildInsights/jump-to-asset";
    readonly SettingsService settings;
    readonly IFileDialogService dialogs;
    readonly Action<Guid> revealAsset;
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
    public BuildInsightsPanel(SettingsService settings, IFileDialogService dialogs, Action<Guid> revealAsset)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        this.revealAsset = revealAsset ?? throw new ArgumentNullException(nameof(revealAsset));
        columns = new TableColumns<AssetRow>(
        [
            TableColumn<AssetRow>.Of("Asset", static row => row.Asset.ProjectRelativePath, id: "asset",
                width: TableLength.Star(), comparer: StringComparer.OrdinalIgnoreCase),
            TableColumn<AssetRow>.Of("Type", static row => row.Asset.AssetType, id: "type",
                width: TableLength.Pixels(110), comparer: StringComparer.OrdinalIgnoreCase),
            TableColumn<AssetRow>.Of("Reason", static row => row.Asset.Reason.ToString(), id: "reason",
                width: TableLength.Pixels(120), comparer: StringComparer.OrdinalIgnoreCase),
            TableColumn<AssetRow>.Of("Packaged", static row => row.Asset.PackagedBytes, id: "size",
                width: TableLength.Pixels(100), classes: ["end"], comparer: Comparer<long>.Default),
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

            Summary(gui, report);
            ReportDetails(gui, report);
            Filters(gui);
            Assets(gui);
            Inspector(gui);
        }
    }

    void Header(Gui gui)
    {
        using (gui.Node(-1, ThemeTokens.Current.Scale(32f), "buildInsights/header").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(8f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText("Build Insights", ThemeTokens.Current.Text(15f), ThemeTokens.Current.Ink,
                centerInRect: false);
            using (gui.Node().Expand().Enter()) { }
            if (gui.Button("Open manifest", id: openManifestId).Clicked)
            {
                OpenManifest();
            }

            if (manifestPath is not null)
            {
                gui.DrawText(Path.GetFileName(manifestPath), ThemeTokens.Current.Text(11f),
                    ThemeTokens.Current.InkDim, centerInRect: false);
            }
        }
    }

    void Summary(Gui gui, BuildInsightReportData data)
    {
        var value = data.Summary;
        using (gui.Node(-1, ThemeTokens.Current.Scale(52f), "buildInsights/summary").ExpandWidth()
                   .Direction(Axis.Vertical).Gap(3f).Enter())
        {
            Line(gui, $"{value.AssetCount:N0} assets · {value.PackageCount:N0} packages · " +
                $"{Bytes(value.RawBytes)} raw · {Bytes(value.AssetPackagedBytes)} packaged · " +
                $"{Bytes(value.PackageFileBytes)} on disk", ThemeTokens.Current.Ink);
            Line(gui, $"Engine {value.EngineVersion} · Profile {value.ProfileId} · " +
                $"Revision {value.SourceRevision ?? "unknown"}", ThemeTokens.Current.InkDim);
            var untracked = data.IncludeReasons.FirstOrDefault(static item => item.Reason == "Untracked");
            Line(gui, $"Untracked: {untracked?.AssetCount ?? 0:N0} assets, " +
                $"{Bytes(untracked?.PackagedBytes ?? 0)} · Findings: {data.Findings.Count:N0}",
                ThemeTokens.Current.InkDim);
        }
    }

    void Filters(Gui gui)
    {
        using (gui.Node(-1, ThemeTokens.Current.Scale(34f), "buildInsights/filters").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f).Enter())
        {
            gui.TextInput(ref filter, placeholder: "Filter assets", id: "buildInsights/filter").Width(220f);
            foreach (var option in new[] { "All", "Largest", "Untracked", "Duplicates", "Broken refs" })
            {
                if (gui.Button(option, id: $"buildInsights/scope/{option}").Clicked && scope != option)
                {
                    scope = option;
                    projectionKey = null;
                }
            }
        }
    }

    void ReportDetails(Gui gui, BuildInsightReportData data)
    {
        if (gui.Button(showReportDetails ? "Hide report details" : "Show report details",
                id: "buildInsights/report-details").Clicked)
        {
            showReportDetails = !showReportDetails;
        }

        if (!showReportDetails)
        {
            return;
        }

        using (gui.Node(-1, ThemeTokens.Current.Scale(150f), "buildInsights/report-details/content")
                   .ExpandWidth().Direction(Axis.Vertical).Gap(2f).Padding(4f).Enter())
        {
            gui.ScrollY();
            Line(gui, "Categories", ThemeTokens.Current.Ink);
            foreach (var category in data.Categories)
            {
                Line(gui, $"{category.AssetType} · {category.AssetCount:N0} assets · " +
                    $"{Bytes(category.RawBytes)} raw / {Bytes(category.PackagedBytes)} packaged",
                    ThemeTokens.Current.InkDim);
            }

            Line(gui, "Packages", ThemeTokens.Current.Ink);
            foreach (var package in data.PackageRollups)
            {
                Line(gui, $"{package.PackageId} · {package.MatchedAssetCount:N0} assets · " +
                    $"{Bytes(package.PackageFileBytes)} · {package.FileName}", ThemeTokens.Current.InkDim);
            }

            Line(gui, "Findings", ThemeTokens.Current.Ink);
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
            Line(gui, "No assets match this filter.", ThemeTokens.Current.InkDim);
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

        using (gui.Node(-1, -1, "buildInsights/inspector").ExpandWidth().Direction(Axis.Vertical).Gap(4f)
                   .Padding(4f, 6f).Enter())
        {
            gui.ScrollY();
            Line(gui, selected.ProjectRelativePath, ThemeTokens.Current.Ink);
            Line(gui, $"{selected.Id:D} · source {selected.SourceGuid:D} · {selected.AssetType} · " +
                $"{Bytes(selected.RawBytes)} raw / {Bytes(selected.PackagedBytes)} packaged",
                ThemeTokens.Current.InkDim);
            Line(gui, $"{selected.Reason} · {selected.CompressionMethod} · " +
                $"{(selected.Encrypted ? "encrypted" : "not encrypted")} · " +
                $"packages: {string.Join(", ", selected.Packages)}", ThemeTokens.Current.InkDim);
            if (gui.Button("Jump to Asset", id: jumpToAssetId).Clicked)
            {
                revealAsset(selected.Id);
            }

            Witness(gui);
            Roots(gui);
            Neighborhood(gui, up: true, "Callers");
            Neighborhood(gui, up: false, "Callees");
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

    List<AssetRow> ProjectRows()
    {
        var key = $"{scope}\n{filter}\n{manifest!.Assets.Count}";
        if (string.Equals(projectionKey, key, StringComparison.Ordinal) && cachedRows is not null)
        {
            return cachedRows;
        }

        projectionKey = key;
        IEnumerable<BuildManifestAsset> assets = manifest!.Assets;
        if (scope == "Largest")
        {
            assets = assets.OrderByDescending(static asset => asset.PackagedBytes)
                .ThenBy(static asset => asset.ProjectRelativePath, StringComparer.Ordinal).Take(50);
        }
        else if (scope == "Untracked")
        {
            var unused = graph!.Unused().Select(static asset => asset.Id).ToHashSet();
            assets = assets.Where(asset => unused.Contains(asset.Id));
        }
        else if (scope == "Duplicates")
        {
            var duplicateIds = report!.Duplicates.Select(static item => item.Id).ToHashSet();
            assets = assets.Where(asset => duplicateIds.Contains(asset.Id));
        }
        else if (scope == "Broken refs")
        {
            var known = manifest.Assets.Select(static asset => asset.Id).ToHashSet();
            assets = assets.Where(asset => asset.DirectDependencies.Any(id => !known.Contains(id)));
        }

        if (!string.IsNullOrWhiteSpace(filter))
        {
            assets = assets.Where(asset => asset.ProjectRelativePath.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || asset.AssetType.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || asset.Id.ToString("D").Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        cachedRows = [.. assets.Select(static asset => new AssetRow(asset))];
        return cachedRows;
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

    static void Line(Gui gui, string text, GuiColor color)
    {
        using (gui.Node(-1, ThemeTokens.Current.Scale(22f), $"buildInsights/line/{text}").ExpandWidth()
                   .AlignContentY(0.5f).Enter())
        {
            gui.DrawText(text, ThemeTokens.Current.Text(11f), color, centerInRect: false);
        }
    }

    static string Bytes(long value) => $"{value:N0} B";

    sealed record AssetRow(BuildManifestAsset Asset);
}

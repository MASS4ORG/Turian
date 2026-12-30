using System.Globalization;
using System.Text.Json;
using Gaya.Sdk;
using Guinevere;
using Turian.Editor.Core;
using Turian.Engine.Core;

namespace Turian.BuildInsights.Studio;

/// <summary>Shows what the last build ships, why, and what is worth fixing.</summary>
[PublicAPI]
public sealed partial class BuildInsightsPanel : IPanel
{
    const int assetsTab = 1;
    const int issuesTab = 2;
    const long checkInterval = 1000;

    readonly SettingsService settings;
    readonly IFileDialogService dialogs;
    readonly BuildDeliverySession deliveries;
    readonly Action<Guid> revealAsset;
    readonly Action build;
    readonly Action openPackages;
    readonly HashSet<Guid> edited = [];
    readonly HashSet<BuildIssueKind> expanded = [];
    readonly Stack<Guid> back = [];
    readonly Dictionary<Guid, string> startingPoints = [];

    string? project;
    IReadOnlyList<BuildManifestFile> builds = [];
    BuildManifestFile? external;
    (string Path, DateTime Written)? newest;
    long checkedAt = -checkInterval;
    string? queuedPath;

    string? manifestPath;
    BuildManifest? manifest;
    BuildReport? report;
    string? error;
    IReadOnlyList<BuildIssue> issues = [];
    BuildDelivery? delivery;
    Guid profileId;
    bool editable;
    int deliveryVersion;

    int tab;
    Guid? selected;
    Action? pending;

    /// <summary>Creates the panel over the open project's builds.</summary>
    /// <param name="settings">Provides the current project.</param>
    /// <param name="dialogs">Opens a manifest from elsewhere.</param>
    /// <param name="deliveries">Edits the package choices of build profiles.</param>
    /// <param name="revealAsset">Shows a project asset in the Assets panel.</param>
    /// <param name="build">Builds the active profile.</param>
    /// <param name="openPackages">Opens the Asset Packages window.</param>
    public BuildInsightsPanel(SettingsService settings, IFileDialogService dialogs, BuildDeliverySession deliveries,
        Action<Guid> revealAsset, Action build, Action openPackages)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        this.deliveries = deliveries ?? throw new ArgumentNullException(nameof(deliveries));
        this.revealAsset = revealAsset ?? throw new ArgumentNullException(nameof(revealAsset));
        this.build = build ?? throw new ArgumentNullException(nameof(build));
        this.openPackages = openPackages ?? throw new ArgumentNullException(nameof(openPackages));
        InitializeTable();
    }

    static ThemeTokens Theme => ThemeTokens.Current;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Refresh();
            if (tab == assetsTab && (gui.Input.IsMouseButtonPressed(MouseButton.Back)
                    || gui.Input.IsKeyPressed(KeyboardKey.Left) && (gui.Input.IsKeyDown(KeyboardKey.LeftAlt)
                        || gui.Input.IsKeyDown(KeyboardKey.RightAlt))))
            {
                GoBack();
            }
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(Theme.Scale(6f)).Padding(Theme.Scale(8f)).Enter())
        {
            Header(gui);
            if (error is not null)
            {
                Paragraph(gui, "buildInsights/error", error, Theme.Error);
            }

            if (report is null)
            {
                Empty(gui);
            }
            else
            {
                Tabs(gui);
            }
        }

        if (gui.Pass != Pass.Pass2Render || pending is not { } action)
        {
            return;
        }

        pending = null;
        action();
    }

    void Header(Gui gui)
    {
        using (gui.Node(-1, Theme.Scale(30f), "buildInsights/header").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(6f)).AlignContentY(0.5f).Enter())
        {
            gui.DrawText("Build Insights", Theme.Text(13f), Theme.Ink, centerInRect: false);
            BuildPicker(gui);
            using (gui.Node().Expand().Enter()) { }
            if (report is not null && gui.Button("Build", id: "buildInsights/build").Clicked)
            {
                pending = build;
            }

            if (gui.Button("Asset Packages", id: "buildInsights/packages").Clicked)
            {
                pending = openPackages;
            }

            if (gui.Button("Open file…", id: "buildInsights/open").Clicked)
            {
                pending = OpenFile;
            }
        }
    }

    void BuildPicker(Gui gui)
    {
        BuildManifestFile[] choices = external is null ? [.. builds] : [external, .. builds];
        if (choices.Length == 0)
        {
            return;
        }

        var current = Array.FindIndex(choices, choice => choice.Path == manifestPath);
        var index = current;
        Content[] labels =
        [
            .. choices.Select(static choice => (Content)string.Create(CultureInfo.InvariantCulture,
                $"{choice.DisplayName} · {choice.WrittenUtc.ToLocalTime():d MMM HH:mm}")),
        ];
        gui.Dropdown(labels, ref index, id: "buildInsights/build-picker").Width(Theme.Scale(230f));
        if (index != current && index >= 0)
        {
            var path = choices[index].Path;
            pending = () => Load(path);
        }
    }

    void Empty(Gui gui)
    {
        using (gui.Node(-1, -1, "buildInsights/empty").Expand().Direction(Axis.Vertical).Gap(Theme.Scale(8f))
                   .AlignContentX(0.5f).AlignContentY(0.4f).Enter())
        {
            if (project is null)
            {
                gui.DrawText("Open a project, or open a build manifest file.", Theme.Text(12f), Theme.InkDim);
                return;
            }

            gui.DrawText(builds.Count == 0
                    ? "No build yet. Build the game to see what it ships."
                    : "Build again, or pick another build above.", Theme.Text(12f), Theme.InkDim);
            if (gui.Button("Build", id: "buildInsights/empty-build").Clicked)
            {
                pending = build;
            }
        }
    }

    void Tabs(Gui gui)
    {
        Content[] titles = ["Overview", $"Assets {report!.Rows.Count}", $"Issues {issues.Count}"];
        var index = tab;
        gui.TabBar(ref index, titles, showBorder: false, id: "buildInsights/tabs");
        if (index != tab)
        {
            var chosen = index;
            pending = () => tab = chosen;
        }

        switch (tab)
        {
            case assetsTab:
                Assets(gui);
                break;
            case issuesTab:
                Issues(gui);
                break;
            default:
                Overview(gui);
                break;
        }
    }

    // Project switches, new builds and edits from any window are picked up at the start of a frame.
    void Refresh()
    {
        var active = settings.Settings?.ProjectAbsoluteDir;
        if (!string.Equals(project, active, StringComparison.Ordinal))
        {
            project = active;
            builds = [];
            external = null;
            newest = null;
            checkedAt = -checkInterval;
            Unload();
        }

        if (queuedPath is { } queued)
        {
            queuedPath = null;
            external = new BuildManifestFile(queued, Path.GetFileName(queued), File.GetLastWriteTimeUtc(queued));
            Load(queued);
        }

        if (project is not null && Environment.TickCount64 - checkedAt >= checkInterval)
        {
            checkedAt = Environment.TickCount64;
            FindBuilds(project);
        }

        if (manifest is not null && deliveryVersion != deliveries.Version)
        {
            ReadDelivery();
        }
    }

    void FindBuilds(string root)
    {
        try
        {
            builds = BuildAssetInventory.FindBuilds(root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (builds.Count > 0 && newest != (builds[0].Path, builds[0].WrittenUtc))
        {
            newest = (builds[0].Path, builds[0].WrittenUtc);
            Load(builds[0].Path);
        }
    }

    void Unload()
    {
        manifestPath = null;
        manifest = null;
        report = null;
        issues = [];
        error = null;
        selected = null;
        back.Clear();
        edited.Clear();
        ResetFilters();
    }

    void Load(string path)
    {
        var keep = selected;
        Unload();
        manifestPath = path;
        try
        {
            manifest = BuildManifest.Load(path);
            report = new BuildReport(manifest);
            ReadDelivery();
            ReadStartingPoints();
            selected = keep is { } key && report.Find(key) is not null ? key : null;
            SyncSelection();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            manifest = null;
            report = null;
            error = "Could not load this build manifest. Choose a valid manifest and try again.";
        }
    }

    void ReadDelivery()
    {
        deliveryVersion = deliveries.Version;
        _ = Guid.TryParse(manifest!.ProfileId, out profileId);
        var listing = settings.Settings is { } current
            ? BuildProfiles.List(current).FirstOrDefault(p => p.Id == profileId)
            : null;
        editable = listing is not null;
        delivery = listing?.Profile.Profile.Delivery;
        issues = BuildIssues.Find(manifest, delivery, manifestPath);
    }

    void Edit(IReadOnlyList<Guid> ids, string label, Action<BuildDelivery> change)
    {
        if (deliveries.Edit(profileId, label, change))
        {
            edited.UnionWith(ids);
            error = null;
        }
        else
        {
            error = "Could not save the build profile.";
        }

        ReadDelivery();
    }

    void OpenFile()
    {
        var opened = project;
        dialogs.Show(new FileDialogRequest
        {
            Mode = FileDialogMode.OpenFile,
            Title = "Open Build Manifest",
            StartPath = project is null ? null : Path.Combine(project, "Output"),
            Filters = [FileDialogFilter.Of("Build manifest", ".json")],
            OnComplete = path =>
            {
                if (opened == project)
                {
                    queuedPath = path;
                }
            },
        });
    }
}

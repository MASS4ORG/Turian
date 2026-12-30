namespace Gaya.Plugin.Turian;

/// <summary>
/// The Asset Packages window, Unity's Addressables Groups counterpart: what each package of a build profile holds and
/// why, edited by drag and drop, with the selected row's details beside the tree.
/// </summary>
sealed partial class AssetPackagesPanel : IPanel, IDisposable
{
    const float toolbarHeight = 28f;

    readonly SettingsService settings;
    readonly BuildDeliverySession deliveries;
    readonly BuildManager build;
    readonly BackgroundTaskRunner tasks;
    readonly UnsavedWork unsaved;
    readonly AssetRevealService reveal;
    readonly Action<string> showPanel;
    readonly ILogger logger;
    readonly StudioLocalization text;
    readonly IFileIcons? fileIcons;

    IReadOnlyList<BuildProfileListing> profiles = [];
    Guid selectedProfile;
    BuildDelivery delivery = new();
    string? platform;
    string inventoryKey = string.Empty;
    (string Root, DateTime Project, DateTime Profile, DateTime Catalog, int Revision)? listedFrom;
    int revision;
    volatile int builds;

    Task<(BuildManifest Inventory, IReadOnlyDictionary<Guid, long> Stored)>? loading;
    string loadingKey = string.Empty;
    (BuildManifest Inventory, IReadOnlyDictionary<Guid, long> Stored)? loaded;
    string loadedKey = string.Empty;
    string? loadError;
    AssetPackageModel? model;
    Action? pending;
    string? notice;

    public AssetPackagesPanel(SettingsService settings, BuildDeliverySession deliveries, BuildManager build,
        BackgroundTaskRunner tasks, UnsavedWork unsaved, AssetRevealService reveal, Action<string> showPanel,
        ILogger logger, StudioLocalization? localization = null, IFileIcons? fileIcons = null)
    {
        this.settings = settings;
        this.deliveries = deliveries;
        this.build = build;
        this.tasks = tasks;
        this.unsaved = unsaved;
        this.reveal = reveal;
        this.showPanel = showPanel;
        this.logger = logger;
        this.fileIcons = fileIcons;
        text = localization ?? new StudioLocalization();
        state.SetExpanded(AssetPackageModel.UnusedKey, false);
        state.SetExpanded(AssetPackageModel.LeftOutKey, false);
        deliveries.Changed += Invalidate;
        build.TaskRunner.TaskCompleted += OnBuildCompleted;
    }

    static ThemeTokens Theme => ThemeTokens.Current;

    /// <summary>The background read of the project's assets, when one was started.</summary>
    internal Task? Loading => loading;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (settings.Settings is not { } project)
        {
            return;
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            Refresh(project);
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap)).Padding(8f).Enter())
        {
            if (profiles.Count == 0)
            {
                NoProfile(gui);
            }
            else
            {
                Toolbar(gui);
                Banners(gui);
                Body(gui);
            }
        }

        gui.CascadeMenu(ref menuOpen, menuAt, PopulateMenu, id: "assetPackages/menu");

        if (gui.Pass != Pass.Pass2Render || pending is not { } action)
        {
            return;
        }

        pending = null;
        action();
    }

    void Invalidate() => revision++;

    void OnBuildCompleted(BuildTaskStatus status) => builds++;

    static DateTime Written(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

    /// <summary>
    /// Follows the files the tree is made of: the profiles are listed again when one changed, and the assets are read
    /// again, off the UI thread, only when what a build sees changed.
    /// </summary>
    void Refresh(AppSettings project)
    {
        if (deliveries.RequestedProfile is { } requested)
        {
            deliveries.RequestedProfile = null;
            if (requested != selectedProfile)
            {
                SelectProfile(requested);
            }
        }

        var root = project.ProjectAbsoluteDir;
        var stamp = (root, Written(ProjectAsset.PathIn(project.AssetsAbsoluteDir)),
            Written(profiles.FirstOrDefault(p => p.Id == selectedProfile)?.Profile.Path ?? string.Empty),
            Written(Path.Combine(root, ".Cache", "assetCatalog.json")), revision + builds);
        var changed = listedFrom != stamp;
        if (changed)
        {
            listedFrom = stamp;
            Sync(project);
        }

        if (loading is not { IsCompleted: true } done || loadingKey == loadedKey)
        {
            return;
        }

        // What was asked for changed while reading, such as another profile; read again.
        if (loadingKey != inventoryKey)
        {
            Sync(project);
            return;
        }

        loadedKey = loadingKey;
        if (done.IsCompletedSuccessfully)
        {
            loaded = done.Result;
            loadError = null;
            Plan(project);
        }
        else
        {
            loadError = done.Exception?.GetBaseException().Message;
            logger.LogWarning("Asset packages could not read the assets: {Message}", loadError);
        }
    }

    void Sync(AppSettings project)
    {
        profiles = BuildProfiles.List(project);
        var listing = profiles.FirstOrDefault(p => p.Id == selectedProfile)
                      ?? profiles.FirstOrDefault(static p => p.IsActive) ?? profiles.FirstOrDefault();
        if (listing is null)
        {
            selectedProfile = Guid.Empty;
            return;
        }

        selectedProfile = listing.Id;
        var profile = listing.Profile.Profile;
        delivery = profile.Delivery ?? new BuildDelivery();
        platform = profile.Platform;

        // The policy does not change what is read from disk, so editing it only plans again.
        profile.Delivery = null;
        var root = project.ProjectAbsoluteDir;
        inventoryKey = string.Join('|', root, Written(Path.Combine(root, ".Cache", "assetCatalog.json")).Ticks,
            builds, listing.Id, Serializer.Serialize(profile));
        if (inventoryKey != loadingKey && loading is not { IsCompleted: false })
        {
            var source = new BuildAppSettings { ProjectAbsoluteDir = root, Title = project.Title };
            var id = listing.Id;
            loadingKey = inventoryKey;
            loading = Task.Run(() => (BuildAssetInventory.Read(source, profile, logger), StoredSizes(root, id)));
        }

        Plan(project);
    }

    void Plan(AppSettings project)
    {
        if (loaded is not { } assets)
        {
            return;
        }

        model = AssetPackageModel.Build(assets.Inventory, delivery, project.TitleToPathFriendly, platform,
            assets.Stored);
        rowsStale = true;
    }

    // The newest build of the profile knows what each asset takes once compressed.
    static IReadOnlyDictionary<Guid, long> StoredSizes(string root, Guid profileId)
    {
        var id = profileId.ToString("D");
        foreach (var file in BuildAssetInventory.FindBuilds(root))
        {
            try
            {
                var manifest = BuildManifest.Load(file.Path);
                if (string.Equals(manifest.ProfileId, id, StringComparison.OrdinalIgnoreCase))
                {
                    return manifest.Assets.Where(static a => a.PackagedBytes > 0)
                        .GroupBy(static a => a.Id).ToDictionary(static g => g.Key, static g => g.First().PackagedBytes);
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // A manifest that cannot be read only means estimated sizes.
            }
        }

        return new Dictionary<Guid, long>();
    }

    void NoProfile(Gui gui)
    {
        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(8f).AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText(T("Packages belong to a build profile. Add one first."), Theme.Text(12f), Theme.InkDim);
            if (gui.Button(T("Build Profiles…"), id: "assetPackages/profiles").Clicked)
            {
                pending = () => showPanel(GayaPlugin.BuildProfilesPanelId);
            }
        }
    }

    void Toolbar(Gui gui)
    {
        using (gui.Node(-1, Theme.Scale(toolbarHeight), "assetPackages/toolbar").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(8f).AlignContentY(0.5f).Enter())
        {
            var index = Math.Max(0, profiles.ToList().FindIndex(p => p.Id == selectedProfile));
            var before = index;
            gui.Dropdown([.. profiles.Select(static p => p.Profile.Name)], ref index, id: "assetPackages/profile")
                .Width(Theme.Scale(160f));
            if (index != before)
            {
                var id = profiles[index].Id;
                pending = () => SelectProfile(id);
            }

            if (gui.Button(T("+ New Package"), enabled: model is not null, id: "assetPackages/new").Clicked)
            {
                pending = () => NewPackage([]);
            }

            gui.TextInput(ref search, placeholder: T("Search assets…"), id: "assetPackages/search").ExpandWidth();
            if (model is not null && loading is { IsCompleted: false })
            {
                gui.DrawText(T("Reading assets…"), Theme.Text(11f), Theme.InkDim, centerInRect: false);
            }

            if (gui.Button(T("Build"), id: "assetPackages/build").Clicked)
            {
                pending = Build;
            }
        }
    }

    void SelectProfile(Guid id)
    {
        selectedProfile = id;
        model = null;
        loaded = null;
        loadedKey = string.Empty;
        state.SetSelection([]);
        notice = null;
        Invalidate();
    }

    void Build()
    {
        if (settings.Settings is not { } project || !unsaved.SaveBefore("export") ||
            BuildProfiles.List(project).FirstOrDefault(p => p.Id == selectedProfile) is not { } listing)
        {
            return;
        }

        StudioCommands.RunExport(tasks, (token, step) => build.ExportAsync(listing.Profile, false, token, step));
    }

    void Body(Gui gui)
    {
        using (gui.Node(-1, -1, "assetPackages/body").Expand().Direction(Axis.Horizontal).Enter())
        {
            if (model is null)
            {
                gui.DrawText(loadError is null
                        ? T("Reading assets…")
                        : text.T("The assets could not be read: {0}", loadError),
                    Theme.Text(12f), loadError is null ? Theme.InkDim : Theme.Error);
                return;
            }

            using (gui.Node(-1, -1, "assetPackages/left").ExpandWidth(split).ExpandHeight()
                       .Direction(Axis.Vertical).Gap(2f).Enter())
            {
                Tree(gui);
            }

            gui.Splitter(ref split, Axis.Horizontal, min: 0.3f).Width(3f);
            using (gui.Node(-1, -1, "assetPackages/details").ExpandWidth(1f - split).ExpandHeight().Enter())
            {
                Details(gui);
            }
        }
    }

    string T(string source) => text.T(source);

    /// <inheritdoc />
    public void Dispose()
    {
        deliveries.Changed -= Invalidate;
        build.TaskRunner.TaskCompleted -= OnBuildCompleted;
    }
}

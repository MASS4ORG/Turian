using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gaya.Plugin.Turian;

sealed partial class BuildProfilesPanel
{
    static readonly JsonSerializerOptions DeliveryJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    string? deliveryDraft;
    string? deliveryError;
    string packageIdDraft = string.Empty;
    string? packageError;
    string assetSearch = string.Empty;
    string? selectedPackage;
    Dictionary<Guid, string>? packageAssets;
    bool advancedDelivery;
    bool assetPackagesOpen;

    void Delivery(Gui gui, BuildProfile profile)
    {
        var packages = profile.Delivery?.Packages ?? [];
        var summary = packages.Count == 0
            ? T("Uses the default package")
            : text.T("{0} custom packages · {1} asset assignments", packages.Count,
                packages.Sum(static package => package.Roots.Count));
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(5f).Padding(4f).Enter())
        {
            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(8f).AlignContentY(0.5f).Enter())
            {
                if (gui.Button(assetPackagesOpen ? T("Hide Asset Packages") : T("Asset Packages…"),
                        id: "buildProfiles/delivery/open").Clicked)
                {
                    assetPackagesOpen = !assetPackagesOpen;
                    packageAssets = null;
                    CloseDelivery();
                }
                gui.DrawText(summary, Theme.Text(11f), Theme.InkDim, centerInRect: false);
            }

            if (assetPackagesOpen)
            {
                ExpandedDelivery(gui, profile);
            }
        }
    }

    void ExpandedDelivery(Gui gui, BuildProfile profile)
    {
        var delivery = profile.Delivery;
        var packages = delivery?.Packages ?? [];
        var defaultPackage = packages.Where(package => package.Role == BuildPackageRole.Base &&
                (package.Platforms.Count == 0 || package.Platforms.Contains(profile.Platform, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(static package => package.Id, StringComparer.Ordinal).FirstOrDefault();

        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(5f).Enter())
        {
            gui.TextInput(ref packageIdDraft, placeholder: T("New package name"), id: "buildProfiles/delivery/package-id")
                .ExpandWidth();
            if (gui.Button(T("Add base package"), id: "buildProfiles/delivery/create").Clicked)
            {
                pending = () => CreateBasePackage(profile, packageIdDraft.Trim());
            }
        }

        if (delivery is not null)
        {
            var legacy = delivery.LegacyShipUntracked;
            if (gui.Checkbox(ref legacy, T("Include unassigned assets"), id: "buildProfiles/delivery/legacy").Changed)
            {
                delivery.LegacyShipUntracked = legacy;
                Edited();
            }
        }

        if (packages.Count > 0)
        {
            var index = packages.FindIndex(package => package.Id == selectedPackage);
            if (index < 0)
            {
                index = defaultPackage is null ? 0 : packages.IndexOf(defaultPackage);
            }

            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(5f).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(T("Package"), Theme.Text(11f), Theme.Ink, centerInRect: false);
                gui.Dropdown([.. packages.Select(static package => package.Id + ".oap")],
                    ref index, id: "buildProfiles/delivery/package").ExpandWidth();
            }

            var package = packages[index];
            selectedPackage = package.Id;
            gui.DrawText(defaultPackage is null
                    ? T("Assigned assets bring their dependencies.")
                    : text.T("Assigned assets bring dependencies. Startup and settings go to {0}.", defaultPackage.Id),
                Theme.Text(10f), Theme.InkDim, centerInRect: false);
            PackageAssignments(gui, profile, package);
        }

        if (packageError is not null)
        {
            gui.DrawText(packageError, Theme.Text(11f), Theme.Error, centerInRect: false);
        }

        if (gui.Button(advancedDelivery ? T("Hide advanced delivery settings") : T("Advanced delivery settings"),
                id: "buildProfiles/delivery/advanced").Clicked)
        {
            advancedDelivery = !advancedDelivery;
            CloseDelivery();
        }

        if (advancedDelivery)
        {
            AdvancedDelivery(gui, profile);
        }
    }

    void PackageAssignments(Gui gui, BuildProfile profile, BuildPackageDefinition package)
    {
        packageAssets ??= LoadPackageAssets();
        if (package.Folders.Count > 0 || package.Labels.Count > 0)
        {
            gui.DrawText(text.T("{0} folder rules · {1} label rules", package.Folders.Count, package.Labels.Count),
                Theme.Text(10f), Theme.InkDim, centerInRect: false);
        }
        if (package.Roots.Count > 0)
        {
            gui.DrawText(T("Assigned assets"), Theme.Text(11f), Theme.Ink, centerInRect: false);
        }

        foreach (var id in package.Roots)
        {
            var path = packageAssets.GetValueOrDefault(id);
            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(5f).AlignContentY(0.5f).Enter())
            {
                if (gui.Button(T("Remove"), id: $"buildProfiles/delivery/remove/{package.Id}/{id:N}").Clicked)
                {
                    pending = () => RemoveRoot(profile, package.Id, id);
                }
                gui.DrawText(path ?? text.T("Asset unavailable ({0})", id.ToString("N")),
                    Theme.Text(11f), path is null ? Theme.Error : Theme.InkDim, centerInRect: false);
            }
        }

        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(5f).Enter())
        {
            gui.TextInput(ref assetSearch, placeholder: T("Search assets to assign"),
                id: "buildProfiles/delivery/search").ExpandWidth();
            if (gui.Button(T("Refresh assets"), id: "buildProfiles/delivery/refresh").Clicked)
            {
                pending = () => packageAssets = LoadPackageAssets();
            }
        }

        var roots = package.Roots.ToHashSet();
        var search = assetSearch.Trim();
        var results = packageAssets.Where(asset => !roots.Contains(asset.Key) &&
            asset.Value.Contains(search, StringComparison.OrdinalIgnoreCase)).Take(7).ToArray();
        if (results.Length == 0)
        {
            gui.DrawText(T("No matching assets to assign."), Theme.Text(10f), Theme.InkDim, centerInRect: false);
        }
        foreach (var (id, path) in results.Take(6))
        {
            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(5f).AlignContentY(0.5f).Enter())
            {
                if (gui.Button(T("Add"), id: $"buildProfiles/delivery/add/{package.Id}/{id:N}").Clicked)
                {
                    pending = () => AddRoot(profile, package.Id, id);
                }
                gui.DrawText(path, Theme.Text(11f), Theme.InkDim, centerInRect: false);
            }
        }
        if (results.Length > 6)
        {
            gui.DrawText(T("Refine the search to see more assets."), Theme.Text(10f), Theme.InkDim, centerInRect: false);
        }
    }

    void AdvancedDelivery(Gui gui, BuildProfile profile)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(4f).Enter())
        {
            gui.DrawText(T("Folder and label roots, exclusions, budgets, validation rules and package options are available here."),
                Theme.Text(10f), Theme.InkDim, centerInRect: false);
            if (deliveryDraft is not { } draft)
            {
                if (gui.Button(T("Edit delivery JSON"), id: "buildProfiles/delivery/edit").Clicked)
                {
                    pending = () => deliveryDraft = JsonSerializer.Serialize(profile.Delivery ?? new BuildDelivery(),
                        DeliveryJson);
                }

                return;
            }

            gui.TextArea(ref draft, id: "buildProfiles/delivery/json").ExpandWidth().Height(Theme.Scale(220f));
            deliveryDraft = draft;
            if (deliveryError is { } problem)
            {
                gui.DrawText(problem, Theme.Text(11f), Theme.Error, centerInRect: false);
            }

            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(6f).Enter())
            {
                if (gui.Button(T("Apply delivery settings"), id: "buildProfiles/delivery/apply").Clicked)
                {
                    pending = () => ApplyDelivery(profile, draft);
                }

                if (gui.Button(T("Cancel"), id: "buildProfiles/delivery/cancel").Clicked)
                {
                    pending = CloseDelivery;
                }

                if (profile.Delivery is not null &&
                    gui.Button(T("Restore defaults"), id: "buildProfiles/delivery/defaults").Clicked)
                {
                    pending = () => ApplyDelivery(profile, "null");
                }
            }
        }
    }

    Dictionary<Guid, string> LoadPackageAssets() => assets.GetAssetsSnapshot()
        .Where(static asset => asset.AssetId != Guid.Empty && asset.ParentAssetId == Guid.Empty &&
            !string.IsNullOrWhiteSpace(asset.SourceRelativePath) && !Path.IsPathRooted(asset.SourceRelativePath) &&
            Path.GetExtension(asset.SourceRelativePath).ToLowerInvariant() is not (".cs" or ".blend" or ".max"))
        .OrderBy(static asset => asset.SourceRelativePath, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(static asset => asset.AssetId, static asset => asset.SourceRelativePath.Replace('\\', '/'));

    void CreateBasePackage(BuildProfile profile, string id)
    {
        if (!BuildPackagePlanner.IsValidPackageId(id))
        {
            packageError = T("Enter a filename using letters, digits, dots, underscores or hyphens.");
            return;
        }

        profile.Delivery ??= new BuildDelivery();
        if (profile.Delivery.Packages.Any(package => string.Equals(package.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            packageError = T("A package with that name already exists.");
            return;
        }

        profile.Delivery.Packages.Add(new BuildPackageDefinition { Id = id, Role = BuildPackageRole.Base });
        selectedPackage = id;
        packageIdDraft = string.Empty;
        packageError = null;
        Edited();
    }

    void AddRoot(BuildProfile profile, string packageId, Guid id)
    {
        var package = profile.Delivery?.Packages.FirstOrDefault(candidate => candidate.Id == packageId);
        if (package is null || package.Roots.Contains(id))
        {
            return;
        }

        if (profile.Delivery?.Exclude.Contains(id) == true)
        {
            packageError = T("Remove this asset from the exclusions in Advanced delivery settings before assigning it.");
            return;
        }

        package.Roots.Add(id);
        packageError = null;
        Edited();
    }

    void RemoveRoot(BuildProfile profile, string packageId, Guid id)
    {
        var package = profile.Delivery?.Packages.FirstOrDefault(candidate => candidate.Id == packageId);
        if (package?.Roots.Remove(id) == true)
        {
            Edited();
        }
    }

    void ApplyDelivery(BuildProfile profile, string draft)
    {
        try
        {
            profile.Delivery = JsonSerializer.Deserialize<BuildDelivery>(draft, DeliveryJson);
            Edited();
            CloseDelivery();
        }
        catch (JsonException exception)
        {
            deliveryError = text.T("Check the delivery JSON near line {0}.", (exception.LineNumber ?? 0) + 1);
        }
    }

    void CloseDelivery()
    {
        deliveryDraft = null;
        deliveryError = null;
    }
}

namespace Gaya.Packages.Editor;

public sealed partial class BricksController
{
    BrickPresentationHandle? presentation;
    string? presentationKey;

    /// <summary>
    /// The presentation of the selected brick, loading in the background on first request: the store's copy when its
    /// registry serves one, else the brick's own folder. Null, with no request made, when the brick has none.
    /// </summary>
    /// <param name="brick">The selected brick.</param>
    /// <param name="resolved">The brick as the workspace resolves it, or null when it is not in use.</param>
    /// <returns>The handle the inspector draws, or null.</returns>
    public BrickPresentationHandle? PresentationFor(CatalogBrick brick, ResolvedPackage? resolved)
    {
        ArgumentNullException.ThrowIfNull(brick);
        var manifest = resolved?.Manifest ?? brick.Manifest;
        if (manifest is null)
        {
            return null;
        }

        var root = resolved?.RootPath ?? LocalRoot(brick);
        var listing = ListingFor(brick, manifest);
        var store = listing?.Presentation;
        if (!BrickPresentationLoader.Wants(manifest, root, store))
        {
            return null;
        }

        var key = PresentationKey(brick, root, store);
        if (presentation is not null && presentationKey == key)
        {
            return presentation;
        }

        var handle = new BrickPresentationHandle(manifest.Presentation);
        presentation = handle;
        presentationKey = key;
        var cache = Path.Combine(Store.Root, ".registry-cache", "presentation");
        var token = TokenFor(listing);
        handle.Start(() => BrickPresentationLoader.LoadAsync(manifest, root, store, token, cache, null, CancellationToken.None));
        return handle;
    }

    // A store describes its newest version only, so a brick in use at an older one shows its own files, unless
    // that copy declares no presentation, when the store's gallery is better than none.
    RegistryListing? ListingFor(CatalogBrick brick, PackageManifest manifest) =>
        registryListings.FirstOrDefault(l => l.Id == brick.Id && l.Presentation is not null
            && AppliesTo(brick, manifest, l));

    static bool AppliesTo(CatalogBrick brick, PackageManifest manifest, RegistryListing listing) =>
        manifest.Presentation is null || brick.InstalledVersion is null || brick.InstalledVersion == listing.Latest;

    static string PresentationKey(CatalogBrick brick, string? root, StorePresentation? store)
    {
        var version = brick.IsInstalled ? brick.InstalledVersion : brick.LatestVersion;
        return $"{brick.Id}@{version}|{root}|{store?.Media.Count}|{store?.Readme?.Length}";
    }

    string? TokenFor(RegistryListing? listing)
    {
        var registry = listing is null ? null : Registries.FirstOrDefault(r => r.Name == listing.Registry);
        return registry is null ? null : RegistryClient.TokenFor(registry);
    }

    // A linked folder, else the newest copy in the shared store.
    static string? LocalRoot(CatalogBrick brick) => brick.Link is { } link && Directory.Exists(link)
        ? link
        : brick.Downloads.Where(d => d.Version == brick.InstalledVersion).Select(static d => d.Folder).FirstOrDefault();
}

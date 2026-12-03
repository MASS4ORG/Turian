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
        // A store describes its newest version only, so a brick in use at an older one shows its own files, unless
        // that copy declares no presentation, when the store's gallery is better than none.
        var listing = registryListings.FirstOrDefault(l => l.Id == brick.Id && l.Presentation is not null
            && (brick.InstalledVersion is null || brick.InstalledVersion == l.Latest || manifest.Presentation is null));
        var store = listing?.Presentation;
        if (!BrickPresentationLoader.Wants(manifest, root, store))
        {
            return null;
        }

        var version = brick.IsInstalled ? brick.InstalledVersion : brick.LatestVersion;
        var key = $"{brick.Id}@{version}|{root}|{store?.Media.Count}|{store?.Readme?.Length}";
        if (presentation is not null && presentationKey == key)
        {
            return presentation;
        }

        var handle = new BrickPresentationHandle(manifest.Presentation);
        presentation = handle;
        presentationKey = key;
        var cache = Path.Combine(Store.Root, ".registry-cache", "presentation");
        var registry = listing is null ? null : Registries.FirstOrDefault(r => r.Name == listing.Registry);
        var token = registry is null ? null : RegistryClient.TokenFor(registry);
        handle.Start(() => BrickPresentationLoader.LoadAsync(manifest, root, store, token, cache, null, CancellationToken.None));
        return handle;
    }

    // A linked folder, else the newest copy in the shared store.
    static string? LocalRoot(CatalogBrick brick) => brick.Link is { } link && Directory.Exists(link)
        ? link
        : brick.Downloads.Where(d => d.Version == brick.InstalledVersion).Select(static d => d.Folder).FirstOrDefault();
}

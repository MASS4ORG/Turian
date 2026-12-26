namespace Turian.Engine.Core;

/// <summary>
/// Shares one loaded clip or skeleton per database between every animator, and forgets them all when the database
/// reports a reimport.
/// </summary>
sealed class AnimationAssetCache
{
    static readonly ConditionalWeakTable<AssetDatabase, AnimationAssetCache> caches = [];

    readonly ConcurrentDictionary<Guid, Asset> loaded = [];
    int version;

    /// <summary>Gets a number that changes when holders of loaded assets must resolve them again.</summary>
    internal int Version => Volatile.Read(ref version);

    internal static AnimationAssetCache Of(AssetDatabase database) => caches.GetValue(database, static key =>
    {
        var cache = new AnimationAssetCache();
        key.AssetReimported += cache.Invalidate;
        return cache;
    });

    // Failures are not kept, so an asset registered later is still found.
    internal T? Resolve<T>(AssetDatabase database, Guid assetId, Func<Stream, T?> read) where T : Asset
    {
        if (loaded.TryGetValue(assetId, out var cached))
        {
            return cached as T;
        }

        if (assetId == Guid.Empty
            || !database.TryGetAssetProvider(assetId, out var provider)
            || provider is null)
        {
            return null;
        }

        try
        {
            using var stream = provider.GetAssetStream();
            var asset = read(stream);
            if (asset is null)
            {
                return null;
            }

            asset.Id = assetId;
            return (T)loaded.GetOrAdd(assetId, asset);
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to read animation asset {AssetId}", assetId);
            return null;
        }
    }

    void Invalidate(Guid assetId)
    {
        loaded.Clear();
        Interlocked.Increment(ref version);
    }
}

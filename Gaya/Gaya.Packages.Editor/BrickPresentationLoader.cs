using System.Net.Http.Headers;

namespace Gaya.Packages.Editor;

/// <summary>A brick's presentation files, as bytes.</summary>
/// <param name="Readme">The README text, or null when there is none.</param>
/// <param name="Images">Image path or URL, as the manifest or store writes it → its bytes; an unreadable image is absent.</param>
/// <param name="Declared">The screenshots and videos to show when they come from a store; null to use the manifest's.</param>
public sealed record BrickMedia(string? Readme, IReadOnlyDictionary<string, byte[]> Images,
    PackagePresentation? Declared = null);

/// <summary>
/// Finds where a brick's presentation comes from and reads it: the store's copy when the registry serves one, else the
/// brick's own folder, else nothing, so the inspector keeps the description. Remote files are cached on disk and read
/// from there afterwards.
/// </summary>
public static class BrickPresentationLoader
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Whether a brick has any presentation to show, without reading or requesting anything.</summary>
    /// <param name="manifest">The brick's manifest.</param>
    /// <param name="localRoot">The brick's folder on this machine, or null when it has none.</param>
    /// <param name="store">What the store presents of the brick, or null.</param>
    /// <returns>True when the store, the manifest or the folder's <c>README.md</c> has something to show.</returns>
    public static bool Wants(PackageManifest manifest, string? localRoot, StorePresentation? store = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return store is not null || manifest.Presentation is not null
               || localRoot is not null && File.Exists(Path.Combine(localRoot, PackagePresentation.DefaultReadme));
    }

    /// <summary>Reads the presentation from the best source; never throws for a missing or failing file.</summary>
    /// <param name="manifest">The brick's manifest.</param>
    /// <param name="localRoot">The brick's folder on this machine, or null.</param>
    /// <param name="store">What the store presents of the brick, or null for a plain registry.</param>
    /// <param name="token">The registry's access token, sent with media requests, or null.</param>
    /// <param name="cacheDirectory">Where downloaded files are kept.</param>
    /// <param name="http">The HTTP client to use; a shared one when null.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <returns>The files found, or null when no source has any.</returns>
    public static async Task<BrickMedia?> LoadAsync(PackageManifest manifest, string? localRoot, StorePresentation? store,
        string? token, string cacheDirectory, HttpClient? http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (store is not null)
        {
            var media = await Remote(manifest, store, token, cacheDirectory, http ?? Http, cancellationToken).ConfigureAwait(false);
            if (media is not null)
            {
                return media;
            }
        }

        return localRoot is null ? null : Local(manifest, localRoot);
    }

    static BrickMedia? Local(PackageManifest manifest, string root)
    {
        var declared = manifest.Presentation;
        var folder = declared is null ? root : BrickLayout.PathOf(root, manifest, BrickLayout.Presentation);
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var path in Paths(declared))
        {
            if (Safe(folder, path) is { } file && new FileInfo(file) is { Exists: true } info
                && info.Length <= BrickPresentation.MaxImageBytes)
            {
                images[path] = images[$"{PresentationFolder(manifest)}/{path}"] = File.ReadAllBytes(file);
            }
        }

        string? readme = null;
        if ((BrickPresentation.RootReadme(root, manifest) ?? Safe(folder, declared?.Readme ?? PackagePresentation.DefaultReadme)) is { } readmeFile
            && new FileInfo(readmeFile) is { Exists: true } readmeInfo && readmeInfo.Length <= BrickPresentation.MaxReadmeBytes)
        {
            readme = File.ReadAllText(readmeFile);
        }

        return readme is null && images.Count == 0 ? null : new BrickMedia(readme, images);
    }

    static string PresentationFolder(PackageManifest manifest) =>
        BrickLayout.RelativePathOf(manifest, BrickLayout.Presentation).TrimEnd('/');

    // The file under the folder, or null when the path would leave it.
    static string? Safe(string folder, string path)
    {
        var full = Path.GetFullPath(Path.Combine(folder, path));
        return full.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    // The store's README is inline; its images are fetched, the cover first, and videos, YouTube and links are links.
    static async Task<BrickMedia?> Remote(PackageManifest manifest, StorePresentation store, string? token, string cacheDirectory, HttpClient http,
        CancellationToken cancellationToken)
    {
        var shots = store.Media.Where(static m => m.Kind == "image" && m.Url is not null)
            .OrderByDescending(static m => m.IsCover).ThenBy(static m => m.Position).Take(BrickPresentation.MaxImages).ToList();
        var videos = store.Media.Where(static m => m.Kind != "image" && m.Url is not null).OrderBy(static m => m.Position).ToList();
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var url in shots.Select(static m => m.Url!).Concat(videos.Where(static v => v.PosterUrl is not null).Select(static v => v.PosterUrl!)))
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                && await Fetch(http, url, token, cacheDirectory, BrickPresentation.MaxImageBytes, cancellationToken)
                    .ConfigureAwait(false) is { } bytes)
            {
                images[url] = bytes;
            }
        }

        // A README refers to its images by their path in the brick: relative to the presentation folder or the brick root.
        var prefix = PresentationFolder(manifest);
        foreach (var shot in shots.Where(m => m.ArchivePath is not null && images.ContainsKey(m.Url!)))
        {
            images[shot.ArchivePath!] = images[shot.Url!];
            images[$"{prefix}/{shot.ArchivePath}"] = images[shot.Url!];
        }

        var declared = new PackagePresentation
        {
            Images = [.. shots.Select(static m => new PresentationImage(m.Url!, m.Caption))],
            Videos = [.. videos.Select(static m => new PresentationVideo(m.Url!, m.PosterUrl, m.Caption))],
        };
        return store.Readme is null && shots.Count == 0 && videos.Count == 0 ? null : new BrickMedia(store.Readme, images, declared);
    }

    static IEnumerable<string> Paths(PackagePresentation? declared) => declared is null
        ? []
        : (declared.Images ?? []).Select(static i => i.Path)
            .Concat((declared.Videos ?? []).Where(static v => v.Poster is not null).Select(static v => v.Poster!))
            .Distinct(StringComparer.Ordinal);

    // The file's bytes from the cache, else from the store (and cached); null for any failure or an oversized file.
    static async Task<byte[]?> Fetch(HttpClient http, string url, string? token, string cacheDirectory, long limit,
        CancellationToken cancellationToken)
    {
        var cached = Path.Combine(cacheDirectory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..24]);
        try
        {
            if (File.Exists(cached))
            {
                return await File.ReadAllBytesAsync(cached, cancellationToken).ConfigureAwait(false);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > limit)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await body.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (buffer.Length > limit)
            {
                return null;
            }

            Directory.CreateDirectory(cacheDirectory);
            var bytes = buffer.ToArray();
            await File.WriteAllBytesAsync(cached, bytes, cancellationToken).ConfigureAwait(false);
            return bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}

using System.Net;

namespace Gaya.Tests;

/// <summary>Where a brick's presentation comes from, and the rules that keep reading it cheap: no source, no request.</summary>
public sealed class BrickPresentationLoaderTests : IDisposable
{
    static readonly StorePresentation Store = new("# Store",
    [
        new StoreMedia("image", "https://store.test/m/2", "Second", null, false, "shots/two.png", 2),
        new StoreMedia("image", "https://store.test/m/1", "Cover", null, true, "cover.png", 1),
        new StoreMedia("image", "https://store.test/m/gone", "Gone", null, false, null, 3),
        new StoreMedia("youtube", "https://youtu.be/x", "Demo", "https://store.test/m/poster", false, null, 4),
    ]);

    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-presentation-{Guid.NewGuid():N}");

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    static PackageManifest Manifest(bool presented) => new()
    {
        Name = "com.acme.shots",
        Version = SemanticVersion.Parse("1.0.0"),
        Presentation = presented
            ? new PackagePresentation { Images = [new PresentationImage("cover.png", "Cover")] }
            : null,
    };

    string Brick(bool presented, bool readme)
    {
        var brick = Path.Combine(root, "brick");
        var folder = BrickLayout.PathOf(brick, Manifest(true), BrickLayout.Presentation);
        Directory.CreateDirectory(presented ? folder : brick);
        if (presented)
        {
            File.WriteAllText(Path.Combine(folder, "README.md"), "# Shots");
            File.WriteAllBytes(Path.Combine(folder, "cover.png"), [1, 2, 3]);
        }
        else if (readme)
        {
            File.WriteAllText(Path.Combine(brick, "README.md"), "# Offline");
        }

        return brick;
    }

    /// <summary>A brick with nothing declared and no README asks for nothing; a README or a declaration is enough.</summary>
    [Fact]
    public void WantsOnlyWhatItCanShow()
    {
        Assert.False(BrickPresentationLoader.Wants(Manifest(false), Brick(presented: false, readme: false)));
        Assert.True(BrickPresentationLoader.Wants(Manifest(false), Brick(presented: false, readme: true)));
        Assert.True(BrickPresentationLoader.Wants(Manifest(true), null));
    }

    /// <summary>An installed brick shows its presentation folder offline.</summary>
    [Fact]
    public async Task ReadsThePresentationFolder()
    {
        var media = await BrickPresentationLoader.LoadAsync(Manifest(true), Brick(presented: true, readme: false), null, null,
            root, null, TestContext.Current.CancellationToken);

        Assert.Equal("# Shots", media!.Readme);
        Assert.Equal([1, 2, 3], media.Images["cover.png"]);
    }

    /// <summary>Without a declared presentation the README at the brick's root is shown.</summary>
    [Fact]
    public async Task FallsBackToTheRootReadme()
    {
        var media = await BrickPresentationLoader.LoadAsync(Manifest(false), Brick(presented: false, readme: true), null, null,
            root, null, TestContext.Current.CancellationToken);

        Assert.Equal("# Offline", media!.Readme);
        Assert.Empty(media.Images);
    }

    /// <summary>
    /// The store's README is inline, its images load with the token and the cover first, a README path resolves through
    /// a media item's archive path, and a failed image is only absent; later reads use the cache.
    /// </summary>
    [Fact]
    public async Task StoreMediaAreCachedAndAFailedImageIsAbsent()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new Handler(calls));
        var cache = Path.Combine(root, "cache");

        var media = await BrickPresentationLoader.LoadAsync(Manifest(false), null, Store, "tok", cache, http,
            TestContext.Current.CancellationToken);
        var requests = calls.Count;
        await BrickPresentationLoader.LoadAsync(Manifest(false), null, Store, "tok", cache, http,
            TestContext.Current.CancellationToken);

        Assert.Equal("# Store", media!.Readme);
        Assert.Equal(["https://store.test/m/1", "https://store.test/m/2", "https://store.test/m/gone"],
            media.Declared!.Images!.Select(static i => i.Path));
        Assert.Equal("https://youtu.be/x", media.Declared.Videos![0].Url);
        Assert.Equal([1], media.Images["cover.png"]);
        Assert.Equal([2], media.Images["shots/two.png"]);
        Assert.False(media.Images.ContainsKey("https://store.test/m/gone"));
        Assert.Equal(4, requests);
        Assert.Equal(5, calls.Count); // only the missing image is asked again
        Assert.All(calls, static c => Assert.Contains("tok", c, StringComparison.Ordinal));
    }

    /// <summary>A README may name an image from the brick root as well as from the presentation folder.</summary>
    [Fact]
    public async Task ImagesResolveFromTheBrickRoot()
    {
        var manifest = Manifest(true);
        var media = await BrickPresentationLoader.LoadAsync(manifest, Brick(presented: true, readme: false), null, null,
            root, null, TestContext.Current.CancellationToken);
        var prefix = BrickLayout.RelativePathOf(manifest, BrickLayout.Presentation).TrimEnd('/');

        Assert.Equal([1, 2, 3], media!.Images[$"{prefix}/cover.png"]);

        using var http = new HttpClient(new Handler([]));
        media = await BrickPresentationLoader.LoadAsync(manifest, null, Store, null, Path.Combine(root, "cache"), http,
            TestContext.Current.CancellationToken);
        Assert.Equal([1], media!.Images[$"{prefix}/cover.png"]);
    }

    /// <summary>A store with nothing to show leaves the brick's own files.</summary>
    [Fact]
    public async Task AnEmptyStorePresentationFallsBackToTheFolder()
    {
        var media = await BrickPresentationLoader.LoadAsync(Manifest(true), Brick(presented: true, readme: false),
            new StorePresentation(null, []), null, Path.Combine(root, "cache"), null, TestContext.Current.CancellationToken);

        Assert.Equal("# Shots", media!.Readme);
    }

    sealed class Handler(List<string> calls) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            calls.Add($"{request.RequestUri!.AbsoluteUri} {request.Headers.Authorization?.Parameter}");
            return Task.FromResult(request.RequestUri.AbsolutePath switch
            {
                "/m/1" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) },
                "/m/2" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([2]) },
                "/m/poster" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([3]) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        }
    }
}

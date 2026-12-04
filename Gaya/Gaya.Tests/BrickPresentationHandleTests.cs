namespace Gaya.Tests;

/// <summary>The inspector's view of a brick's presentation while its files load in the background.</summary>
public sealed class BrickPresentationHandleTests
{
    static PackagePresentation Declared() => new()
    {
        Images = [new PresentationImage("cover.png")],
        Videos = [new PresentationVideo("https://example.com/demo")],
    };

    static async Task WaitUntilLoaded(BrickPresentationHandle handle)
    {
        for (var attempt = 0; handle.Loading && attempt < 2000; attempt++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Before the files arrive, the manifest's screenshots and videos are shown.</summary>
    [Fact]
    public void ShowsDeclaredMediaWhileFilesLoad()
    {
        var handle = new BrickPresentationHandle(Declared());

        Assert.Single(handle.Images);
        Assert.Single(handle.Videos);
        Assert.Null(handle.Media);
        Assert.True(handle.Loading);
    }

    /// <summary>Without a manifest and before any files arrive, there is nothing to show.</summary>
    [Fact]
    public void EmptyWhenNothingIsDeclaredOrLoaded()
    {
        var handle = new BrickPresentationHandle(null);

        Assert.Empty(handle.Images);
        Assert.Empty(handle.Videos);
        Assert.Null(handle.ImageAt("cover.png"));
    }

    /// <summary>Loaded files that declare their own media replace the manifest's.</summary>
    [Fact]
    public async Task PrefersLoadedDeclaredMedia()
    {
        var store = new PackagePresentation { Images = [new PresentationImage("store.png"), new PresentationImage("b.png")] };
        var handle = new BrickPresentationHandle(Declared());

        handle.Start(() => Task.FromResult<BrickMedia?>(new BrickMedia(null, new Dictionary<string, byte[]>(), store)));
        await WaitUntilLoaded(handle);

        Assert.False(handle.Loading);
        Assert.Equal(2, handle.Images.Count);
        Assert.Empty(handle.Videos);
    }

    /// <summary>Loaded files without declared media fall back to the manifest's screenshots and videos.</summary>
    [Fact]
    public async Task FallsBackToManifestMediaWhenStoreDeclaresNone()
    {
        var handle = new BrickPresentationHandle(Declared());

        handle.Start(static () => Task.FromResult<BrickMedia?>(new BrickMedia("# Readme",new Dictionary<string, byte[]>())));
        await WaitUntilLoaded(handle);

        Assert.NotNull(handle.Media);
        Assert.Single(handle.Images);
        Assert.Single(handle.Videos);
    }

    /// <summary>A failing loader still ends the loading state, leaving no media.</summary>
    [Fact]
    public async Task StopsLoadingWhenTheLoaderFails()
    {
        var handle = new BrickPresentationHandle(null);

        handle.Start(static () => Task.FromException<BrickMedia?>(new IOException("unreadable")));
        for (var attempt = 0; handle.Loading && attempt < 2000; attempt++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.False(handle.Loading);
        Assert.Null(handle.Media);
    }

    /// <summary>An image missing from the loaded files has no bitmap, and nothing is cached for it.</summary>
    [Fact]
    public async Task ImageAtIsNullForMissingFiles()
    {
        var handle = new BrickPresentationHandle(null);

        handle.Start(static () => Task.FromResult<BrickMedia?>(new BrickMedia(null, new Dictionary<string, byte[]>())));
        await WaitUntilLoaded(handle);

        Assert.Null(handle.ImageAt("missing.png"));
    }
}

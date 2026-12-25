namespace Gaya.Tests;

/// <summary>The shared store of downloaded bricks.</summary>
public sealed class PackageStoreTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-store-{Guid.NewGuid():N}");

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Deleting a version waits for whoever is still reading one of its files.</summary>
    [Fact]
    public async Task DeleteWaitsForAReaderToLetGo()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to delete an open file.");
        var store = new PackageStore(root);
        var folder = store.PackagePath("user.mateo.read", "abc");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "README.md");
        await File.WriteAllTextAsync(file, "read me", TestContext.Current.CancellationToken);

        var reader = File.OpenRead(file);
        var release = Task.Run(async () =>
        {
            await Task.Delay(300, TestContext.Current.CancellationToken);
            await reader.DisposeAsync();
        }, TestContext.Current.CancellationToken);

        Assert.True(store.Delete(folder));
        await release;
        Assert.False(Directory.Exists(folder));
    }
}

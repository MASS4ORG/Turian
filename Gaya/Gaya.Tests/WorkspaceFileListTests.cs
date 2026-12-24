namespace Gaya.Tests;

/// <summary>A workspace's files come from source control when it knows them, else from a walk of the folder.</summary>
public sealed class WorkspaceFileListTests : IDisposable
{
    readonly TaskWorkspaceFolder folder = new();

    /// <inheritdoc />
    public void Dispose() => folder.Dispose();

    async Task<string[]> List(IWorkspaceFiles? files) =>
        [.. (await WorkspaceFileList.ListAsync(files, folder.Root, TestContext.Current.CancellationToken))
            .Select(path => Path.GetRelativePath(folder.Root, path).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    /// <summary>A walk reaches nested folders and leaves tool and build folders out.</summary>
    [Fact]
    public async Task AWalkSkipsBuildFolders()
    {
        folder.Write("a.txt", "");
        folder.Write("src/deep/b.cs", "");
        folder.Write("bin/c.dll", "");
        folder.Write("src/obj/d.dll", "");
        var unknown = Substitute.For<IWorkspaceFiles>();
        unknown.ListAsync(folder.Root, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<string>?)null);

        Assert.Equal(["a.txt", "src/deep/b.cs"], await List(null));
        Assert.Equal(["a.txt", "src/deep/b.cs"], await List(unknown));
    }

    /// <summary>The source control's listing is used as is, a listed folder being walked.</summary>
    [Fact]
    public async Task TheSourceListingIsUsed()
    {
        var file = folder.Write("tracked.cs", "");
        folder.Write("ignored.cs", "");
        folder.Write("nested/inner.cs", "");
        var source = Substitute.For<IWorkspaceFiles>();
        source.ListAsync(folder.Root, Arg.Any<CancellationToken>())
            .Returns([file, Path.Combine(folder.Root, "nested")]);

        Assert.Equal(["nested/inner.cs", "tracked.cs"], await List(source));
    }
}

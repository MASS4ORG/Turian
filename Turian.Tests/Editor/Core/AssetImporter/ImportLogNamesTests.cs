namespace Turian.Tests;

/// <summary>Checks how <see cref="ImportLogNames"/> turns paths and ids into display text.</summary>
public sealed class ImportLogNamesTests
{
    static readonly Guid Id = Guid.Parse("3f2a1c4e-5b6d-4e7f-8a9b-0c1d2e3f4a5b");

    /// <summary>A path below the project root loses the root and keeps forward slashes.</summary>
    [Theory]
    [InlineData("/work/p/Assets/Models/Chair.fbx", "/work/p", "Assets/Models/Chair.fbx")]
    [InlineData("/work/p/Assets/Models/Chair.fbx", "/work/p/", "Assets/Models/Chair.fbx")]
    [InlineData("C:\\work\\p\\Assets\\Chair.fbx", "C:\\work\\p", "Assets/Chair.fbx")]
    [InlineData("C:\\work\\p\\Assets\\Chair.fbx", "C:/work/p/", "Assets/Chair.fbx")]
    [InlineData("/work/p/.Cache/Assets/by-guid/x/model.glb", "/work/p", ".Cache/Assets/by-guid/x/model.glb")]
    [InlineData("/work/p", "/work/p", ".")]
    [InlineData("Assets\\Chair.fbx", "/work/p", "Assets/Chair.fbx")]
    public void Relative_StripsTheProjectRoot(string path, string root, string expected) =>
        Assert.Equal(expected, ImportLogNames.Relative(path, root));

    /// <summary>A path outside the project, or any path without a known root, stays as given.</summary>
    [Theory]
    [InlineData("/other/Assets/Chair.fbx", "/work/p", "/other/Assets/Chair.fbx")]
    [InlineData("/work/p2/Assets/Chair.fbx", "/work/p", "/work/p2/Assets/Chair.fbx")]
    [InlineData("C:\\other\\Chair.fbx", "C:\\work\\p", "C:\\other\\Chair.fbx")]
    [InlineData("/work/p/Assets/Chair.fbx", null, "/work/p/Assets/Chair.fbx")]
    [InlineData("/work/p/Assets/Chair.fbx", " ", "/work/p/Assets/Chair.fbx")]
    [InlineData("Assets\\Chair.fbx", null, "Assets/Chair.fbx")]
    public void Relative_KeepsAPathItCannotShorten(string path, string? root, string expected) =>
        Assert.Equal(expected, ImportLogNames.Relative(path, root));

    /// <summary>A missing path has no display text.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Relative_GivesNothingForAMissingPath(string? path) =>
        Assert.Equal(string.Empty, ImportLogNames.Relative(path, "/work/p"));

    /// <summary>A source reads as its relative path followed by its id in parentheses.</summary>
    [Fact]
    public void Source_PutsTheIdInParentheses() =>
        Assert.Equal(
            $"Assets/Models/Chair.fbx ({Id})", ImportLogNames.Source("/work/p/Assets/Models/Chair.fbx", Id, "/work/p"));

    /// <summary>A source without a path is named by its id alone.</summary>
    [Fact]
    public void Source_FallsBackToTheId() => Assert.Equal(Id.ToString(), ImportLogNames.Source(null, Id, "/work/p"));

    /// <summary>The project root is recovered from an import directory's cache layout.</summary>
    [Theory]
    [InlineData("/work/p/.Cache/Assets/by-guid/abc", "/work/p")]
    [InlineData("/work/p/.Cache/Assets/by-guid/abc/", "/work/p")]
    [InlineData("C:\\work\\p\\.Cache\\Assets\\by-guid\\abc", "C:/work/p")]
    [InlineData("/.Cache/Assets/by-guid/abc", "/")]
    public void ProjectRootOf_ReadsTheCacheLayout(string directory, string expected) =>
        Assert.Equal(expected, ImportLogNames.ProjectRootOf(directory));

    /// <summary>A directory outside the cache layout, or a missing one, has no project root.</summary>
    [Theory]
    [InlineData("/work/p/Assets/abc")]
    [InlineData("/work/.Cache/Assets/by-guid")]
    [InlineData("")]
    [InlineData(null)]
    public void ProjectRootOf_GivesNothingOutsideTheLayout(string? directory) =>
        Assert.Null(ImportLogNames.ProjectRootOf(directory));
}

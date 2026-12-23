namespace Gaya.Git.Tests;

/// <summary>Distinguishes repository metadata noise from tracked dependency lock files.</summary>
public sealed class GitWatchFilteringTests
{
    /// <summary>Dependency locks refresh status while temporary Git locks and object writes do not.</summary>
    [Theory]
    [InlineData("Cargo.lock", true)]
    [InlineData("nested/uv.lock", true)]
    [InlineData(".git/index", true)]
    [InlineData(".git/HEAD", true)]
    [InlineData(".git/index.lock", false)]
    [InlineData(".git/objects/ab/cdef", false)]
    [InlineData(".git/logs/HEAD", false)]
    public void LockFilteringOnlyAppliesToGitMetadata(string relative, bool relevant)
    {
        var root = Path.GetFullPath("repository");
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

        Assert.Equal(relevant, GitModel.IsRelevant(root, path));
    }
}

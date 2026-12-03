namespace Turian.Tests.Editor.Core.SceneTree;

/// <summary>Checks hierarchy search results.</summary>
public class SceneTreeSearchTests
{
    /// <summary>Search retains ancestor paths and matches component types.</summary>
    [Fact]
    public void SearchKeepsAncestorPathAndFindsComponentTypes()
    {
        var root = new Node { Name = "Root" };
        var branch = new Node { Name = "Branch" };
        var match = new Node { Name = "Camera target" };
        var other = new Node { Name = "Other" };
        root.Children.Add(branch);
        root.Children.Add(other);
        branch.Children.Add(match);
        match.AddComponent<CameraComponent>();

        var (included, matches) = SceneTreeSearch.Find(root, "camera");
        Assert.Contains(root, included);
        Assert.Contains(branch, included);
        Assert.Contains(match, matches);
        Assert.DoesNotContain(other, included);

        var (typed, typeMatches) = SceneTreeSearch.Find(root, "T:camera");
        Assert.Contains(match, typeMatches);
        Assert.Contains(branch, typed);
        Assert.DoesNotContain(other, typed);
    }
}

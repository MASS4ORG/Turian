using Turian.Editor.CLI;

namespace Turian.Tests;

/// <summary>A named screenshot camera is found anywhere in the scene, by case-insensitive name, and must carry a camera.</summary>
public sealed class SceneScreenshotCameraSearchTests
{
    static Node? Find(Node root, string name) =>
        (Node?)typeof(SceneScreenshot).GetMethod("FindCameraNode", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [root, name]);

    /// <summary>A camera nested under other nodes is found, ignoring the case of the requested name.</summary>
    [Fact]
    public void FindsANestedCameraByName()
    {
        var root = new Node();
        var holder = new Node { Name = "Holder" };
        var camera = new Node { Name = "Shot" };
        camera.AddComponent(new CameraComponent());
        holder.Children.Add(camera);
        root.Children.Add(holder);

        Assert.Same(camera, Find(root, "shot"));
    }

    /// <summary>A node with the right name but no camera, or no node at all, is not a match.</summary>
    [Fact]
    public void IgnoresNodesWithoutACamera()
    {
        var root = new Node();
        root.Children.Add(new Node { Name = "Shot" });

        Assert.Null(Find(root, "Shot"));
        Assert.Null(Find(root, "Missing"));
    }
}

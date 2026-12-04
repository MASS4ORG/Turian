namespace Turian.Tests;

/// <summary>Adding components to nodes: single-instance components are unique, and moving one leaves its old node.</summary>
public sealed class NodeAddComponentTests
{
    /// <summary>A node holds one camera; a second camera is refused and names the node.</summary>
    [Fact]
    public void RejectsASecondSingleInstanceComponent()
    {
        var node = new Node { Name = "Holder" };
        _ = node.AddComponent(new CameraComponent());

        var error = Assert.Throws<InvalidOperationException>(() => node.AddComponent(new CameraComponent()));

        Assert.Contains("Holder", error.Message);
    }

    /// <summary>Adding a component that belongs to another node moves it, leaving the old node without it.</summary>
    [Fact]
    public void MovingAComponentDetachesItFromItsPreviousNode()
    {
        var first = new Node();
        var second = new Node();
        var camera = new CameraComponent();
        _ = first.AddComponent(camera);

        _ = second.AddComponent(camera);

        Assert.Null(first.GetComponent<CameraComponent>());
        Assert.Same(camera, second.GetComponent<CameraComponent>());
    }
}

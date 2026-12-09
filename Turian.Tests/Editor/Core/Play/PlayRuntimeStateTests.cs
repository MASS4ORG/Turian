namespace Turian.Tests;

/// <summary>Checks copied runtime state and revision-checked edits without a renderer.</summary>
public sealed class PlayRuntimeStateTests
{
    /// <summary>Accepts a current node edit and rejects stale revisions without changing the node.</summary>
    [Fact]
    public void AppliesOnlyCurrentRevisionCommands()
    {
        var root = new Node { Name = "Before" };
        var command = new PlayRuntimeCommand(Guid.NewGuid(), 1, 1, 4, 1, root.Id, null, nameof(Node.Name), "\"After\"");

        var accepted = PlayRuntimeState.Apply(root, 4, command, out var revision);

        Assert.True(accepted.Accepted);
        Assert.Equal("After", root.Name);
        Assert.Equal(5, revision);
        Assert.Equal("After", accepted.Snapshot.Root.Name);

        var stale = PlayRuntimeState.Apply(root, revision, command, out var staleRevision);

        Assert.False(stale.Accepted);
        Assert.Equal("After", root.Name);
        Assert.Equal(revision, staleRevision);
        Assert.Equal(revision, stale.Snapshot.SceneRevision);
    }

    /// <summary>The structure signature ignores property values and changes with objects and components.</summary>
    [Fact]
    public void StructureSignatureChangesOnlyWithHierarchyShape()
    {
        var root = new Node { Name = "Root" };
        var child = new Node { Name = "Child" };
        root.Children.Add(child);
        var baseline = PlayRuntimeState.StructureSignature(root);

        child.Name = "Renamed";
        child.IsActive = !child.IsActive;
        Assert.Equal(baseline, PlayRuntimeState.StructureSignature(root));

        child.AddComponent<CameraComponent>();
        var withComponent = PlayRuntimeState.StructureSignature(root);
        Assert.NotEqual(baseline, withComponent);

        root.Children.Add(new Node { Name = "Sibling" });
        Assert.NotEqual(withComponent, PlayRuntimeState.StructureSignature(root));
    }

    /// <summary>An edit to a property hidden with `new` reaches the derived property without throwing.</summary>
    [Fact]
    public void AppliesEditToPropertyHiddenWithNew()
    {
        var root = new Node { Name = "Host" };
        var component = root.AddComponent<HidingComponent>();
        var command = new PlayRuntimeCommand(Guid.NewGuid(), 1, 1, 0, 1, root.Id, component.Id,
            nameof(HidingComponent.Value), "\"Shown\"");

        var result = PlayRuntimeState.Apply(root, 0, command, out var revision);

        Assert.True(result.Accepted);
        Assert.Equal(1, revision);
        Assert.Equal("Shown", component.Value);
        Assert.Equal(0, component.BaseValue);
    }

    /// <summary>A base component with an integer property that derived types may hide.</summary>
    public class HidingBaseComponent : Component
    {
        /// <summary>The base integer value.</summary>
        public virtual int Value { get; set; }

        /// <summary>The base value read without the derived hiding property.</summary>
        public int BaseValue => Value;
    }

    /// <summary>Hides <see cref="HidingBaseComponent.Value"/> with a string-typed property.</summary>
    public sealed class HidingComponent : HidingBaseComponent
    {
        /// <summary>The string value that hides the base integer property.</summary>
        public new string Value { get; set; } = "";
    }
}

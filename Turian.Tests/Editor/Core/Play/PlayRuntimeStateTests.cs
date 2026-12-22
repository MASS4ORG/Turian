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

    /// <summary>Copies node transform and layer values into the worker snapshot.</summary>
    [Fact]
    public void CapturesNodeTransformAndLayers()
    {
        var root = new Node
        {
            Position = new Vector3(1f, 2f, 3f),
            Rotation = new Vector3(4f, 5f, 6f),
            Scale = new Vector3(2f, 3f, 4f),
            PhysicsLayer = 2,
            RenderLayer = 3,
        };

        var snapshot = PlayRuntimeState.Capture(root, 1);

        var form = PlayRuntimeForms.Build(snapshot.Root, (component, member, json) =>
        {
            var command = new PlayRuntimeCommand(Guid.Empty, 0, 0, 1, 1, root.Id, component, member, json);
            Assert.True(PlayRuntimeState.Apply(root, 1, command, out _).Accepted);
        });
        var fields = form.Sections[0].Fields;
        Assert.Equal(root.Position, fields[1].GetValue());
        Assert.Equal(root.Rotation, fields[2].GetValue());
        Assert.Equal(root.Scale, fields[3].GetValue());
        Assert.Equal(root.PhysicsLayer, fields[5].GetValue());
        Assert.Equal(root.RenderLayer, fields[6].GetValue());
        var moved = new Vector3(3f, 2f, 1f);
        fields[1].SetValue(moved);
        Assert.Equal(moved, root.Position);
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

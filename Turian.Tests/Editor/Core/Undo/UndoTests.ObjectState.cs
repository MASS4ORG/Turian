namespace Turian.Tests;

public partial class UndoTests
{
    /// <summary>A component's values come back from its snapshot, and a copy never tracks later edits.</summary>
    [Fact]
    public void ObjectState_RestoresValues()
    {
        var light = new LightComponent { Intensity = 2f };
        var state = ObjectState.Capture(light);

        light.Intensity = 9f;
        Assert.False(state.SameAs(ObjectState.Capture(light)));

        state.Restore(light);
        Assert.Equal(2f, light.Intensity);
        Assert.True(state.SameAs(ObjectState.Capture(light)));
    }

    /// <summary>A node's transform is copied, not shared, so moving the node leaves the snapshot alone.</summary>
    [Fact]
    public void ObjectState_CopiesTransform()
    {
        var node = new Node { Name = "Box" };
        var state = ObjectState.Capture(node);

        node.Position = new Vector3(4f, 0f, 0f);
        state.Restore(node);

        Assert.Equal(Vector3.Zero, node.Transform.Position);
    }

    sealed class LinkComponent : Component
    {
        public Component? Single { get; set; }
        public Component? Missing { get; [UsedImplicitly] set; }
        public Component[] Many { get; set; } = [];
        public List<Component> Listed { get; set; } = [];
        public int Count { get; set; }
    }

    /// <summary>A remapped snapshot swaps every referenced object, in members, arrays and lists, for its replacement.</summary>
    [Fact]
    public void ObjectState_RemapsReferencesOntoReplacements()
    {
        var (oldA, oldB, newA, newB) = (new LightComponent(), new LightComponent(), new LightComponent(), new LightComponent());
        var source = new LinkComponent { Single = oldA, Many = [oldA, oldB], Listed = [oldB], Count = 3 };
        var replacements = new Dictionary<IdObject, IdObject>(ReferenceEqualityComparer.Instance)
        {
            [oldA] = newA,
            [oldB] = newB
        };
        var target = new LinkComponent();

        ObjectState.Capture(source).Remap(typeof(LinkComponent), obj => replacements[obj]).Restore(target);

        Assert.Same(newA, target.Single);
        Assert.Null(target.Missing);
        Assert.Equal([newA, newB], target.Many);
        Assert.Equal([newB], target.Listed);
        Assert.Equal(3, target.Count);
    }

    /// <summary>A node's children come back in their order, with their parent set.</summary>
    [Fact]
    public void ObjectState_RestoresChildren()
    {
        var first = AddChild("First");
        var second = AddChild("Second");
        var state = ObjectState.Capture(root);

        root.Children.Remove(first);
        first.Parent = null;
        root.Children.Add(new Node { Name = "Third" });
        state.Restore(root);

        Assert.Equal([first, second], root.Children);
        Assert.Same(root, first.Parent);
    }
}

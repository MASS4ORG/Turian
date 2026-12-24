namespace Turian.Tests;

public partial class UndoTests
{
    /// <summary>Editing ten mixed lights creates one undo step and restores every original intensity.</summary>
    [Fact]
    public void MultiObjectLightEditIsOneUndoStep()
    {
        var nodes = Enumerable.Range(0, 10).Select(index =>
        {
            var node = AddChild($"Light {index}");
            node.AddComponent(new LightComponent { Intensity = index + 1 });
            return node;
        }).ToArray();
        inspector.SelectMany(nodes, nodes[3]);
        var field = InspectorForms.BuildForNodes(nodes, inspector.CreateMutationNotifier()).Sections[1].Fields
            .Single(field => field.Name == nameof(LightComponent.Intensity));
        Assert.True(field.HasMixedValue);
        Assert.True(field.SetValue(4f));
        EndFrame();
        Assert.Single(undo.History.UndoSteps);
        Assert.All(nodes, node => Assert.Equal(4f, node.GetComponent<LightComponent>()!.Intensity));
        undo.Undo();
        for (var i = 0; i < nodes.Length; i++)
        {
            Assert.Equal(i + 1, nodes[i].GetComponent<LightComponent>()!.Intensity);
        }

        Assert.Equal(nodes, inspector.SelectedNodes);
        Assert.Same(nodes[3], inspector.SelectedNode);
        undo.Redo();
        Assert.All(nodes, node => Assert.Equal(4f, node.GetComponent<LightComponent>()!.Intensity));
    }

    /// <summary>Batch deletion covers selected descendants once and brings all subtrees back in one undo.</summary>
    [Fact]
    public void MultiDeleteAndDuplicateAreSingleSteps()
    {
        var first = AddChild("First");
        var second = AddChild("Second");
        var child = new Node { Name = "Child", Parent = first };
        first.Children.Add(child);
        inspector.SelectMany([first, child, second]);
        var operations = new NodeSelectionOperations(sceneTree, inspector, undo);
        operations.Delete(inspector.SelectedNodes);
        Assert.Empty(root.Children);
        Assert.Single(undo.History.UndoSteps);
        undo.Undo();
        Assert.Equal([first, second], root.Children);
        Assert.Same(first, child.Parent);
        Assert.Contains(child, first.Children);
        var copies = operations.Duplicate([first, child, second]);
        Assert.Equal(2, copies.Count);
        Assert.NotEqual(first.Id, copies[0].Id);
        Assert.Single(copies[0].Children);
        Assert.Equal(4, root.Children.Count);
        undo.Undo();
        Assert.Equal([first, second], root.Children);
        undo.Redo();
        Assert.Equal(4, root.Children.Count);
    }

    /// <summary>Indexed attachments clamp against the destination after removing an existing child.</summary>
    [Fact]
    public void AttachNodePreservesRequestedSiblingOrder()
    {
        var first = AddChild("First");
        var second = AddChild("Second");
        var third = AddChild("Third");
        var inserted = new Node();
        sceneTree.AttachNode(inserted, root, 1);
        Assert.Equal([first, inserted, second, third], root.Children);
        sceneTree.AttachNode(first, root, root.Children.Count);
        Assert.Equal([inserted, second, third, first], root.Children);
        sceneTree.AttachNode(first, root, -1);
        Assert.Equal([first, inserted, second, third], root.Children);
        sceneTree.AttachNode(inserted, null, 0);
        Assert.Null(inserted.Parent);
        Assert.Equal([first, second, third], root.Children);
    }

    /// <summary>Inserting a node in the first position can be undone and redone.</summary>
    [Fact]
    public void ReparentAtFirstPositionCanUndoAndRedo()
    {
        var first = AddChild("First");
        var second = AddChild("Second");
        var target = AddChild("Target");
        var operations = new NodeSelectionOperations(sceneTree, inspector, undo);
        operations.Reparent([target], root, 0);
        Assert.Equal(new[] { target, first, second }, root.Children);
        undo.Undo();
        Assert.Equal(new[] { first, second, target }, root.Children);
        undo.Redo();
        Assert.Equal(new[] { target, first, second }, root.Children);
    }

    /// <summary>Moving several siblings preserves their order at the destination.</summary>
    [Fact]
    public void ReparentMultipleSiblingsPreservesOrder()
    {
        var first = AddChild("First");
        var second = AddChild("Second");
        var third = AddChild("Third");
        var fourth = AddChild("Fourth");
        var operations = new NodeSelectionOperations(sceneTree, inspector, undo);

        operations.Reparent([first, second], root, 4);

        Assert.Equal(new[] { third, fourth, first, second }, root.Children);
        undo.Undo();
        Assert.Equal(new[] { first, second, third, fourth }, root.Children);
    }

    /// <summary>Batch reparenting preserves world placement and undo restores hierarchy and local transforms.</summary>
    [Fact]
    public void MultiReparentPreservesWorldAndRejectsCycles()
    {
        var first = AddChild("First");
        var second = AddChild("Second");
        var target = AddChild("Target");
        first.Position = new Vector3(1, 2, 3);
        second.Position = new Vector3(4, 5, 6);
        target.Position = new Vector3(10, 0, 0);
        var operations = new NodeSelectionOperations(sceneTree, inspector, undo);
        operations.Reparent([first, second], target);
        Assert.Equal(new Vector3(1, 2, 3), first.GlobalTransform.Position);
        Assert.Equal(new Vector3(4, 5, 6), second.GlobalTransform.Position);
        Assert.Single(undo.History.UndoSteps);
        operations.Reparent([target], first);
        Assert.Same(root, target.Parent);
        undo.Undo();
        Assert.Same(root, first.Parent);
        Assert.Same(root, second.Parent);
        Assert.Equal(new Vector3(1, 2, 3), first.Position);
        undo.Redo();
        Assert.Same(target, first.Parent);
        Assert.Same(target, second.Parent);
    }

    /// <summary>Batch duplicates have independent components and map references to copied peers and original externals.</summary>
    [Fact]
    public void MultiDuplicateRemapsPeerReferencesAndKeepsExternalReferences()
    {
        var first = AddChild("First");
        var second = AddChild("Second");
        var external = AddChild("External");
        var linker = new ObjectReferencesTests.Linker { Target = second, Waypoints = [second, external, first] };
        first.AddComponent(linker);
        var copies = new NodeSelectionOperations(sceneTree, inspector, undo).Duplicate([first, second]);
        var copiedLink = copies[0].GetComponent<ObjectReferencesTests.Linker>()!;
        Assert.NotSame(linker, copiedLink);
        Assert.NotEqual(linker.Id, copiedLink.Id);
        Assert.Same(copies[1], copiedLink.Target);
        Assert.Equal([copies[1], external, copies[0]], copiedLink.Waypoints!);
        Assert.Same(second, linker.Target);
        Assert.Single(undo.History.UndoSteps);
        undo.Undo();
        Assert.Equal([first, second, external], root.Children);
        undo.Redo();
        Assert.Contains(copies[0], root.Children);
        Assert.Contains(copies[1], root.Children);
    }
}

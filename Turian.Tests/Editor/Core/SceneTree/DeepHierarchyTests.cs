namespace Turian.Tests;

/// <summary>Verifies that hierarchies nested far deeper than the JSON default allows can be saved, loaded and copied.</summary>
public sealed class DeepHierarchyTests
{
    const int levels = 200;

    /// <summary>A deep scene survives the save and load round trip with every level in place.</summary>
    [Fact]
    public void DeepHierarchySavesAndLoads() =>
        Assert.Equal(levels, Depth(Serializer.LoadData<Node>(Serializer.Serialize(Chain()))!));

    /// <summary>An instance of a deep prefab expands in full and compacts back to its link.</summary>
    [Fact]
    public void DeepPrefabInstanceExpandsAndCompacts()
    {
        var prefabId = Guid.NewGuid();
        var prefab = Serializer.Serialize(Chain());
        string? Load(Guid id) => id == prefabId ? prefab : null;

        var expanded = PrefabInstances.Expand(PrefabInstances.CreateInstanceJson(prefabId, Guid.NewGuid()), Load);
        var node = Serializer.LoadData<Node>(expanded)!;
        Assert.Equal(levels, Depth(node));

        var compact = PrefabInstances.Compact(Serializer.Serialize(node), Load);
        Assert.DoesNotContain("\"Children\"", compact, StringComparison.Ordinal);
    }

    /// <summary>Deep subtrees can be duplicated and go through the clipboard.</summary>
    [Fact]
    public void DeepHierarchyDuplicatesAndCopies()
    {
        var node = Chain();
        Assert.Equal(levels, Depth(Assert.Single(NodeDuplication.Copy([node]))));

        Assert.True(NodeClipboard.TryReadNodes(NodeClipboard.WriteNodes([node]), loader: null, out var pasted));
        Assert.Equal(levels, Depth(Assert.Single(pasted)));
    }

    static Node Chain()
    {
        var root = new Node { Name = "Level" };
        var parent = root;
        for (var i = 1; i < levels; i++)
        {
            parent = new Node { Name = "Level", Parent = parent };
        }

        return root;
    }

    static int Depth(Node node)
    {
        var depth = 1;
        for (; node.Children.Count > 0; node = node.Children[0])
        {
            depth++;
        }

        return depth;
    }
}

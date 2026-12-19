namespace Turian.Tests;

/// <summary>Whether a prefab holds another one, directly, nested or as the variant it is made from.</summary>
public sealed class PrefabContainmentTests
{
    readonly Dictionary<Guid, string> prefabs = [];

    string? Load(Guid id) => prefabs.GetValueOrDefault(id);

    Guid Add(params Guid[] nested)
    {
        var id = Guid.NewGuid();
        var node = Serializer.ParseNode(Serializer.Serialize(new Node { Name = "Prefab" }))!.AsObject();
        node[nameof(Node.Children)] = new JsonArray([.. nested.Select(static inner => Serializer.ParseNode(
            PrefabInstances.CreateInstanceJson(inner, Guid.NewGuid())))]);
        prefabs[id] = node.ToJsonString();
        return id;
    }

    /// <summary>A prefab is its own container, and an unrelated one is not contained.</summary>
    [Fact]
    public void ASelfAndAStrangerAreTold()
    {
        var a = Add();
        var b = Add();

        Assert.True(PrefabInstances.Contains(a, a, Load));
        Assert.False(PrefabInstances.Contains(a, b, Load));
    }

    /// <summary>An instance anywhere below, however deep, counts.</summary>
    [Fact]
    public void NestedInstancesAreFoundAtAnyDepth()
    {
        var leaf = Add();
        var middle = Add(leaf);
        var top = Add(Add(), middle);

        Assert.True(PrefabInstances.Contains(top, middle, Load));
        Assert.True(PrefabInstances.Contains(top, leaf, Load));
        Assert.False(PrefabInstances.Contains(leaf, top, Load));
    }

    /// <summary>A variant holds the prefab it varies, since its root is an instance of it.</summary>
    [Fact]
    public void AVariantContainsItsBase()
    {
        var baseId = Add();
        var variant = Guid.NewGuid();
        prefabs[variant] = PrefabInstances.CreateInstanceJson(baseId, Guid.NewGuid());
        var outer = Add(variant);

        Assert.True(PrefabInstances.Contains(variant, baseId, Load));
        Assert.True(PrefabInstances.Contains(outer, baseId, Load));
    }

    /// <summary>A missing prefab holds nothing, and prefabs that hold each other do not loop.</summary>
    [Fact]
    public void MissingAndMutualPrefabsEnd()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        prefabs[a] = prefabs.GetValueOrDefault(Add(b))!;
        prefabs[b] = prefabs.GetValueOrDefault(Add(a))!;

        Assert.False(PrefabInstances.Contains(a, Guid.NewGuid(), Load));
        Assert.False(PrefabInstances.Contains(Guid.NewGuid(), a, Load));
        Assert.True(PrefabInstances.Contains(a, b, Load));
    }
}

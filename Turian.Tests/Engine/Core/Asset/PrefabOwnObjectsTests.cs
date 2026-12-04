namespace Turian.Tests;

/// <summary>A prefab's own objects are its tree plus what its instances add, and not the content of nested prefabs.</summary>
public sealed class PrefabOwnObjectsTests
{
    static IReadOnlyList<JsonObject> Own(JsonObject node) =>
        ((IEnumerable<JsonObject>)typeof(PrefabInstances).GetMethod("OwnObjects", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [node])!).ToList();

    /// <summary>The tree and the instance additions are all yielded, components and children alike.</summary>
    [Fact]
    public void YieldsTreeAndAddedObjects()
    {
        var node = JsonNode.Parse("""
            {
              "Components": [ { "Type": "a" } ],
              "Children": [ { "Components": [ { "Type": "b" } ] } ],
              "PrefabInstance": {
                "Added": [
                  { "Component": { "Type": "c" } },
                  { "Child": { "Components": [ { "Type": "d" } ] } }
                ]
              }
            }
            """)!.AsObject();

        var objects = Own(node);

        Assert.Equal(7, objects.Count);
        Assert.Same(node, objects[0]);
        Assert.Equal("c", objects.Single(static item => item["Type"]?.GetValue<string>() == "c")["Type"]!.GetValue<string>());
    }

    /// <summary>A node without an instance block yields only its own tree.</summary>
    [Fact]
    public void YieldsOnlyTheTreeWithoutAnInstance()
    {
        var node = JsonNode.Parse("""{ "Components": [ {} ], "Children": [ { "Components": [ {} ] } ] }""")!.AsObject();

        Assert.Equal(4, Own(node).Count);
    }
}

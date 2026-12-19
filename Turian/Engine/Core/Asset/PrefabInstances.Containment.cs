namespace Turian.Engine.Core;

public static partial class PrefabInstances
{
    /// <summary>Whether prefab <paramref name="outer"/> is <paramref name="inner"/> or holds an instance of it, directly or nested.</summary>
    /// <param name="outer">The prefab to search.</param>
    /// <param name="inner">The prefab looked for.</param>
    /// <param name="loadPrefab">Returns a prefab's serialized hierarchy by asset id, or null when it is missing.</param>
    public static bool Contains(Guid outer, Guid inner, Func<Guid, string?> loadPrefab)
    {
        ArgumentNullException.ThrowIfNull(loadPrefab);
        return Reaches(outer, inner, loadPrefab, []);
    }

    static bool Reaches(Guid outer, Guid inner, Func<Guid, string?> loadPrefab, HashSet<Guid> seen)
    {
        if (outer == inner)
        {
            return true;
        }

        return seen.Add(outer) && loadPrefab(outer) is { } json && Serializer.ParseNode(json) is { } root
            && LinkedPrefabs(root).Any(source => Reaches(source, inner, loadPrefab, seen));
    }

    // The prefab of every instance link anywhere in the hierarchy, including instances added inside other instances.
    static IEnumerable<Guid> LinkedPrefabs(JsonNode? node)
    {
        var children = node switch
        {
            JsonObject obj => obj.Select(static pair => pair.Value),
            JsonArray array => array,
            _ => [],
        };
        var own = node is JsonObject owner && owner[instanceMember] is JsonObject link ? ReadSourceId(link) : Guid.Empty;
        var nested = children.SelectMany(LinkedPrefabs);
        return own == Guid.Empty ? nested : nested.Prepend(own);
    }
}

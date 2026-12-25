using System.Buffers;

namespace Turian.Editor.Core.Play;

/// <summary>
/// Keeps two copies of one scene alike: Studio's mirror of the running scene and the worker's live one. Objects are
/// matched by id, and only the members that differ are written.
/// </summary>
public static class SceneMirror
{
    const string ChildrenList = nameof(Node.Children);
    const string ComponentList = nameof(Node.Components);
    const string Before = "~";
    const string Removed = "-";
    const string Partial = "+";

    /// <summary>What <see cref="Sync"/> changed.</summary>
    /// <param name="Added">The nodes and components that are new to the live scene.</param>
    /// <param name="TreeChanged">Whether names, activity or the hierarchy changed.</param>
    public readonly record struct Result(IReadOnlyList<IdObject> Added, bool TreeChanged);

    /// <summary>The compact JSON of a hierarchy, as both ends of the sync write it.</summary>
    /// <param name="root">The hierarchy.</param>
    /// <returns>The UTF-8 bytes.</returns>
    public static byte[] Snapshot(Node root)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            JsonSerializer.Serialize(writer, root, Serializer.JsonOptions);
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The edits between two serialized copies of a scene: by object id, the members that changed.</summary>
    /// <param name="before">The scene before the edits.</param>
    /// <param name="after">The scene with the edits.</param>
    /// <returns>The patch, or null when nothing changed.</returns>
    public static JsonObject? Diff(string before, string after)
    {
        var old = Flatten(before, out _);
        var patch = new JsonObject();
        foreach (var (id, current) in Flatten(after, out _))
        {
            var previous = old.GetValueOrDefault(id);
            var delta = new JsonObject();
            foreach (var (name, value) in current)
            {
                if (previous is not null && previous.TryGetPropertyValue(name, out var was))
                {
                    if (JsonNode.DeepEquals(was, value))
                    {
                        continue;
                    }

                    // Only the changed properties travel, so what the game changed beside them stays.
                    if (was is JsonObject from && value is JsonObject to && SameShape(from, to))
                    {
                        delta[Partial + name] = new JsonObject(to
                            .Where(part => !JsonNode.DeepEquals(from[part.Key], part.Value))
                            .Select(static part => KeyValuePair.Create(part.Key, part.Value?.DeepClone())));
                        continue;
                    }

                    // The receiver merges id lists, so it needs to know what the editor started from.
                    if (name is ChildrenList or ComponentList)
                    {
                        delta[Before + name] = was?.DeepClone();
                    }
                }

                delta[name] = value?.DeepClone();
            }

            var removed = previous?.Where(member => !current.ContainsKey(member.Key))
                .Select(static member => (JsonNode?)member.Key).ToArray() ?? [];
            if (removed.Length > 0)
            {
                delta[Removed] = new JsonArray(removed);
            }

            if (delta.Count > 0)
            {
                patch[id] = delta;
            }
        }

        return patch.Count > 0 ? patch : null;
    }

    /// <summary>
    /// Applies a patch to a serialized scene. Objects the scene no longer has are ignored, and the children and
    /// components it gained or lost on its own are kept that way.
    /// </summary>
    /// <param name="scene">The serialized scene.</param>
    /// <param name="patch">A patch from <see cref="Diff"/>.</param>
    /// <param name="touched">The patched members by object id, for <see cref="Sync"/>.</param>
    /// <returns>The patched scene, serialized.</returns>
    public static string Apply(string scene, JsonObject patch, out Dictionary<Guid, IReadOnlySet<string>?> touched)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var flat = Flatten(scene, out var root);
        touched = [];
        foreach (var (id, node) in patch)
        {
            var delta = node!.AsObject();
            if (!flat.TryGetValue(id, out var target))
            {
                // Only a new object travels whole, with its type.
                if (delta.ContainsKey(ObjectJsonSerializer<Node>.TypeIdProperty))
                {
                    flat[id] = delta.DeepClone().AsObject();
                }

                continue;
            }

            var members = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, value) in delta)
            {
                if (name == Removed)
                {
                    foreach (var removed in value!.AsArray())
                    {
                        target.Remove((string)removed!);
                        members.Add((string)removed!);
                    }
                }
                else if (name.StartsWith(Partial, StringComparison.Ordinal))
                {
                    if (target[name[Partial.Length..]] is JsonObject into)
                    {
                        foreach (var (key, part) in value!.AsObject())
                        {
                            into[key] = part?.DeepClone();
                        }

                        members.Add(name[Partial.Length..]);
                    }
                }
                else if (!name.StartsWith(Before, StringComparison.Ordinal))
                {
                    target[name] = delta[Before + name] is JsonArray was
                        ? Merge(Ids(was), Ids(value), Ids(target[name]))
                        : value?.DeepClone();
                    members.Add(name);
                }
            }

            touched[Guid.Parse(id)] = members;
        }

        return Build(flat, root, [])!.ToJsonString(Serializer.JsonOptions);
    }

    /// <summary>
    /// Makes <paramref name="live"/> match <paramref name="incoming"/> in place, so objects that stay keep their
    /// identity. New objects move over from <paramref name="incoming"/>, which is used up.
    /// </summary>
    /// <param name="live">The hierarchy to update.</param>
    /// <param name="incoming">A freshly loaded copy with the wanted state.</param>
    /// <param name="only">
    /// Limits the writes to these objects (and new ones), each to the named members or, with null, to all of them; a
    /// null dictionary writes every difference.
    /// </param>
    public static Result Sync(Node live, Node incoming,
        IReadOnlyDictionary<Guid, IReadOnlySet<string>?>? only = null)
    {
        var old = new Dictionary<Guid, IdObject>();
        foreach (var target in Objects(live))
        {
            old.TryAdd(target.Id, target);
        }

        IdObject Map(IdObject source) =>
            old.TryGetValue(source.Id, out var found) && found.GetType() == source.GetType() ? found : source;

        var sources = Objects(incoming).ToList();
        // A replaced object is listed by its parent under the same id, so only a full pass puts it there.
        if (only is not null && sources.Any(source => old.TryGetValue(source.Id, out var found)
                && found.GetType() != source.GetType()))
        {
            only = null;
        }

        // Every state is taken before the first restore moves objects out of the incoming hierarchy.
        var wanted = sources
            .Where(source => only is null || only.ContainsKey(source.Id) || ReferenceEquals(Map(source), source))
            .Select(source => (Target: Map(source), State: ObjectState.Capture(source).Remap(source.GetType(), Map),
                IsNew: ReferenceEquals(Map(source), source)))
            .ToList();
        var nodes = old.Values.OfType<Node>().ToList();
        var treeChanged = false;
        foreach (var (target, state, isNew) in wanted)
        {
            var members = only?.GetValueOrDefault(target.Id);
            var current = ObjectState.Capture(target);
            if (current.SameAs(state))
            {
                continue;
            }

            var identity = (target as Node) is { } node ? (node.Name, node.IsActive) : default;
            var structure = Structure(target);
            state.Restore(target, current, isNew || members is null ? null : members.Contains);
            treeChanged |= !structure.SequenceEqual(Structure(target), ReferenceEqualityComparer.Instance)
                || target is Node changed && identity != (changed.Name, changed.IsActive);
        }

        var added = wanted.Where(entry => entry.IsNew).Select(entry => entry.Target).ToList();
        foreach (var node in added.OfType<Node>())
        {
            if (node.Parent is { } parent && !added.Contains(parent))
            {
                node.Awake(parent);
            }
        }

        var reachable = Objects(live).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var node in nodes.Where(node => !reachable.Contains(node) && !node.IsDestroyed))
        {
            node.DestroyImmediate();
        }

        return new Result(added, treeChanged);
    }

    static bool SameShape(JsonObject was, JsonObject now) =>
        was.Count == now.Count && was.All(part => now.ContainsKey(part.Key))
        && JsonNode.DeepEquals(was[ObjectJsonSerializer<Node>.TypeIdProperty],
            now[ObjectJsonSerializer<Node>.TypeIdProperty]);

    static IEnumerable<object> Structure(IdObject target) =>
        target is Node node ? [.. node.Children, .. node.Components] : [];

    /// <summary>Every node and component under and including <paramref name="node"/>.</summary>
    /// <param name="node">The hierarchy.</param>
    public static IEnumerable<IdObject> Objects(Node node)
    {
        yield return node;
        foreach (var component in node.Components)
        {
            yield return component;
        }

        foreach (var nested in node.Children.SelectMany(Objects))
        {
            yield return nested;
        }
    }

    // Every node and component on its own, its lists replaced by ids.
    static Dictionary<string, JsonObject> Flatten(string scene, out string root)
    {
        var flat = new Dictionary<string, JsonObject>(StringComparer.Ordinal);

        string Add(JsonObject source)
        {
            var id = (string)source[nameof(IdObject.Id)]!;
            foreach (var list in new[] { ChildrenList, ComponentList })
            {
                if (source[list] is JsonArray items)
                {
                    source[list] = new JsonArray([.. items.Select(item => (JsonNode?)Add(item!.AsObject()))]);
                }
            }

            flat.TryAdd(id, source);
            return id;
        }

        root = Add(Serializer.ParseNode(scene)!.AsObject());
        return flat;
    }

    static JsonObject? Build(Dictionary<string, JsonObject> flat, string id, HashSet<string> visited)
    {
        if (!flat.TryGetValue(id, out var source) || !visited.Add(id))
        {
            return null;
        }

        var copy = source.DeepClone().AsObject();
        foreach (var list in new[] { ChildrenList, ComponentList })
        {
            if (copy[list] is JsonArray ids)
            {
                copy[list] = new JsonArray([.. Ids(ids).Select(child => Build(flat, child, visited))
                    .Where(static child => child is not null)]);
            }
        }

        return copy;
    }

    static List<string> Ids(JsonNode? list) => list is JsonArray items ? [.. items.Select(static item => (string)item!)] : [];

    // The editor's order, without what the game removed and with what the game added.
    static JsonArray Merge(List<string> was, List<string> edited, List<string> live) => new([
        .. edited.Where(id => !was.Contains(id) || live.Contains(id))
            .Concat(live.Where(id => !was.Contains(id) && !edited.Contains(id)))
            .Select(static id => (JsonNode?)id),
    ]);
}

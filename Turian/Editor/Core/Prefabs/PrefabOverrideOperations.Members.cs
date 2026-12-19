namespace Turian.Editor.Core;

public sealed partial class PrefabOverrideOperations
{
    bool SetMember(IdObject target, string member, JsonNode? json)
    {
        if (MemberNamed(target.GetType(), member) is not { } info)
        {
            return false;
        }

        var type = info is PropertyInfo property ? property.PropertyType : ((FieldInfo)info).FieldType;
        var value = ObjectReferences.IsReferenceMember(type, allowSceneObjects: true)
            ? ResolveReferences(json, type)
            : json?.Deserialize(type, Serializer.JsonOptions);

        if (info is PropertyInfo writable)
        {
            writable.SetValue(target, value);
        }
        else
        {
            ((FieldInfo)info).SetValue(target, value);
        }

        return true;
    }

    // The member's JSON as the prefab would hold it: references by id, translated to the prefab's own ids.
    static bool TryMemberValue(IdObject target, string member, IReadOnlyDictionary<Guid, Guid> sourceIds,
        out JsonNode? json)
    {
        json = null;
        if (MemberNamed(target.GetType(), member) is not { } info)
        {
            return false;
        }

        var type = info is PropertyInfo property ? property.PropertyType : ((FieldInfo)info).FieldType;
        var value = info is PropertyInfo readable ? readable.GetValue(target) : ((FieldInfo)info).GetValue(target);
        if (!ObjectReferences.IsReferenceMember(type, allowSceneObjects: true))
        {
            json = JsonSerializer.SerializeToNode(value, type, Serializer.JsonOptions);
            return true;
        }

        JsonNode? Reference(object? item) => item is IdObject obj
            ? new JsonObject { [ObjectReferences.RefProperty] = sourceIds.GetValueOrDefault(obj.Id, obj.Id).ToString() }
            : null;

        json = value is IEnumerable items ? new JsonArray([.. items.Cast<object?>().Select(Reference)]) : Reference(value);
        return true;
    }

    object? ResolveReferences(JsonNode? json, Type type) =>
        json is JsonArray array ? ResolveArray(array, type) : ResolveReference(json);

    // Resolves each element of a reference array into the array or list type the member declares.
    object ResolveArray(JsonArray array, Type type)
    {
        var elementType = type.IsArray ? type.GetElementType()! : type.GetGenericArguments()[0];
        var resolved = array.Select(item => ResolveReference(item)).ToList();
        if (type.IsArray)
        {
            var result = Array.CreateInstance(elementType, resolved.Count);
            for (var i = 0; i < resolved.Count; i++)
            {
                result.SetValue(resolved[i], i);
            }

            return result;
        }

        var list = (IList)Activator.CreateInstance(type)!;
        foreach (var item in resolved)
        {
            list.Add(item);
        }

        return list;
    }

    object? ResolveReference(JsonNode? json)
    {
        if (json?[ObjectReferences.RefProperty] is not JsonValue value || !value.TryGetValue<string>(out var text)
            || !Guid.TryParse(text, out var id))
        {
            return null;
        }

        if (sceneTree.EditorSceneRoot is { } root && ObjectsById(root).TryGetValue(id, out var sceneObject))
        {
            return sceneObject;
        }

        return loader.LoadContentAsync<DataAsset>(id).GetAwaiter().GetResult();
    }

    static MemberInfo? MemberNamed(Type type, string name) =>
        SerializedMembers.Find(type, name);

    static Node? NodeOf(IdObject target) => target switch
    {
        Node node => node,
        Component component => component.Node,
        _ => null,
    };

    static Dictionary<Guid, IdObject> ObjectsById(Node root)
    {
        var objects = new Dictionary<Guid, IdObject>();
        foreach (var node in Descendants(root))
        {
            objects.TryAdd(node.Id, node);
            foreach (var component in node.Components)
            {
                objects.TryAdd(component.Id, component);
            }
        }

        return objects;
    }

    static IEnumerable<Node> Descendants(Node node) => [node, .. node.Children.SelectMany(Descendants)];

    static JsonObject? Find(JsonObject root, Guid id)
    {
        if (ReadId(root) == id)
        {
            return root;
        }

        foreach (var component in Items(root, nameof(Node.Components)))
        {
            if (ReadId(component) == id)
            {
                return component;
            }
        }

        return Items(root, nameof(Node.Children)).Select(child => Find(child, id)).FirstOrDefault(found => found is not null);
    }

    static IEnumerable<JsonObject> Items(JsonObject node, string member) =>
        node[member] is JsonArray array ? array.OfType<JsonObject>() : [];

    static Guid? ReadId(JsonObject obj) =>
        obj[nameof(IdObject.Id)] is JsonValue value && value.TryGetValue<string>(out var text)
        && Guid.TryParse(text, out var id)
            ? id
            : null;
}

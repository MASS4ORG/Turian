namespace Turian.Editor.Core.Play;

/// <summary>
/// The running game's values of the members a serialized scene does not carry. The worker reads them for the selected
/// nodes; Studio keeps them by mirror object, and the Inspector form of such an object shows them read-only.
/// </summary>
public static class LiveValues
{
    // shortcut: a list shows its first 64 items and a value over 4 KB is left out; page them when one is needed.
    const int MaximumItems = 64;
    const int MaximumValueLength = 4096;

    static readonly ConditionalWeakTable<object, Dictionary<string, string>> Tracked = [];

    /// <summary>Marks a mirror object, so its forms built from now on show the game's values.</summary>
    /// <param name="target">A node or component of the mirror.</param>
    public static void Track(IdObject target) => Tracked.GetOrCreateValue(target);

    /// <summary>Drops an object's values once its mirror is gone.</summary>
    /// <param name="target">A node or component of the mirror.</param>
    public static void Forget(IdObject target) => Tracked.Remove(target);

    /// <summary>The values of the selected nodes and their components, by object id and member name.</summary>
    /// <param name="root">The running scene.</param>
    /// <param name="selected">The ids of the nodes to read.</param>
    public static JsonObject Read(Node root, IReadOnlyCollection<Guid> selected)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(selected);
        var result = new JsonObject();
        foreach (var node in SceneMirror.Objects(root).OfType<Node>().Where(node => selected.Contains(node.Id)))
        {
            foreach (var target in node.Components.Cast<IdObject>().Prepend(node))
            {
                // The form's member list, not the form: building one runs [OnValueChanged] callbacks in the game.
                var values = new JsonObject();
                foreach (var member in FormBuilder.EditableMetadata(target.GetType()))
                {
                    if (IsLive(target.GetType(), member) && TryWrite(member, target, out var value))
                    {
                        values[member.Member.Name] = value;
                    }
                }

                result[target.Id.ToString()] = values;
            }
        }

        return result;
    }

    /// <summary>Takes what <see cref="Read"/> returned for one tracked object; others are ignored.</summary>
    /// <param name="target">A node or component of the mirror.</param>
    /// <param name="values">The reply, by object id.</param>
    public static void Update(IdObject target, JsonObject values)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(values);
        if (!Tracked.TryGetValue(target, out var kept) || values[target.Id.ToString()] is not JsonObject members)
        {
            return;
        }

        kept.Clear();
        foreach (var (name, value) in members)
        {
            kept[name] = value?.ToJsonString() ?? "null";
        }
    }

    /// <summary>The field itself, or for a live member of a tracked object a read-only one over the game's value.</summary>
    internal static FormField Show(FormField field)
    {
        if (field.Metadata is not { } member || !Tracked.TryGetValue(field.Target, out var values)
            || !IsLive(field.Target.GetType(), member))
        {
            return field;
        }

        string? read = null;
        object? value = null;
        var live = FormField.ForAccessors(field.Name, field.ValueType, field.Target, Read, static _ => false,
            member.Attributes, isReadOnly: true);
        live.Label = field.Label;
        // Conditions name members, which an accessor field does not resolve.
        return live.ShowIf(_ => field.IsVisible);

        object? Read()
        {
            if (!values.TryGetValue(field.Name, out var json))
            {
                return field.GetValue();
            }

            if (json != read)
            {
                try
                {
                    value = JsonSerializer.Deserialize(json, field.ValueType, Serializer.JsonOptions);
                    read = json;
                }
                catch (Exception error) when (error is JsonException or NotSupportedException)
                {
                    return field.GetValue();
                }
            }

            return value;
        }
    }

    static bool IsLive(Type type, MemberMetadata member) =>
        !ObjectState.Captures(type, member.Member.Name) && IsPlain(member.ValueType);

    // Only plain data travels: never an interface, a service, a delegate or another reference type.
    static bool IsPlain(Type type) =>
        type.IsArray ? IsValue(type.GetElementType()!)
        : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)
            ? IsValue(type.GenericTypeArguments[0])
            : IsValue(type);

    static bool IsValue(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
        || type is { IsValueType: true, IsByRefLike: false }
        && type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .All(static field => IsValue(field.FieldType));

    // A getter that throws or a value JSON cannot hold is left out; neither may reach the game.
    static bool TryWrite(MemberMetadata member, object target, out JsonNode? json)
    {
        json = null;
        try
        {
            var value = member.GetValue(target);
            if (value is IEnumerable items and not string)
            {
                var element = member.ValueType.IsArray
                    ? member.ValueType.GetElementType()!
                    : member.ValueType.GenericTypeArguments[0];
                json = new JsonArray([.. items.Cast<object?>().Take(MaximumItems)
                    .Select(item => JsonSerializer.SerializeToNode(item, element, Serializer.JsonOptions))]);
            }
            else
            {
                json = JsonSerializer.SerializeToNode(value, member.ValueType, Serializer.JsonOptions);
            }

            return json is null || json.ToJsonString().Length <= MaximumValueLength;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return false;
        }
    }
}

namespace Turian.Editor.Core;

/// <summary>A copied view of the child process scene at one revision.</summary>
public sealed record PlayRuntimeSnapshot(long SceneRevision, PlayRuntimeNode Root);

/// <summary>A node and its child-process components.</summary>
public sealed record PlayRuntimeNode(Guid Id, string Name, bool IsActive,
    IReadOnlyList<PlayRuntimeComponent> Components, IReadOnlyList<PlayRuntimeNode> Children)
{
    /// <summary>The copied node values available to the Inspector.</summary>
    public IReadOnlyList<PlayRuntimeProperty> Properties { get; init; } = [];
}

/// <summary>A component and the safe property values shown by the runtime Inspector.</summary>
public sealed record PlayRuntimeComponent(Guid Id, string Type, bool IsActive,
    IReadOnlyList<PlayRuntimeProperty> Properties);

/// <summary>A serialized runtime property; only simple writable values can be edited.</summary>
public sealed record PlayRuntimeProperty(string Name, string Type, string JsonValue, bool Editable);

/// <summary>A revision-checked edit request for one runtime object property.</summary>
public sealed record PlayRuntimeCommand(Guid SessionId, long Generation, long ProjectRevision,
    long ExpectedSceneRevision, long Sequence, Guid ObjectId, Guid? ComponentId, string Member, string JsonValue);

/// <summary>The result of a runtime edit, including the current snapshot on rejection.</summary>
public sealed record PlayRuntimeResult(bool Accepted, string? Error, PlayRuntimeSnapshot Snapshot);

/// <summary>Builds copied runtime state and applies edits only to explicitly supported values.</summary>
public static class PlayRuntimeState
{
    static readonly HashSet<Type> EditableTypes = [typeof(bool), typeof(byte), typeof(short), typeof(int), typeof(long),
        typeof(float), typeof(double), typeof(string), typeof(Guid), typeof(Vector2), typeof(Vector3), typeof(Vector4)];
    static readonly PropertyInfo[] NodeProperties = [.. new[] { nameof(Node.Position), nameof(Node.Rotation),
        nameof(Node.Scale), nameof(Node.Tags), nameof(Node.PhysicsLayer), nameof(Node.RenderLayer) }
        .Select(static name => typeof(Node).GetProperty(name)!)];

    /// <summary>Copies a scene hierarchy and safe Inspector values.</summary>
    public static PlayRuntimeSnapshot Capture(Node root, long sceneRevision)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new PlayRuntimeSnapshot(sceneRevision, CaptureNode(root));
    }

    /// <summary>
    /// Hashes the node and component ids in hierarchy order. It changes only when objects or components are added,
    /// removed or reordered, so it can tell structural changes apart without serializing values.
    /// </summary>
    /// <param name="root">The hierarchy root.</param>
    /// <returns>The structure hash.</returns>
    public static int StructureSignature(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var hash = new HashCode();
        foreach (var node in Enumerate(root))
        {
            hash.Add(node.Id);
            hash.Add(node.Components.Count);
            foreach (var component in node.Components)
            {
                hash.Add(component.Id);
            }
        }
        return hash.ToHashCode();
    }

    /// <summary>Applies one property edit only when the expected scene revision still matches.</summary>
    public static PlayRuntimeResult Apply(Node root, long sceneRevision, PlayRuntimeCommand command,
        out long nextRevision)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(command);
        var target = Find(root, command.ObjectId, command.ComponentId);
        var member = target is null ? null : FindProperty(target.GetType(), command.Member);
        if (command.ExpectedSceneRevision != sceneRevision || target is null || member?.SetMethod?.IsPublic != true ||
            !CanEdit(member))
        {
            nextRevision = sceneRevision;
            return new PlayRuntimeResult(false, "Stale revision or unsupported runtime property.", Capture(root, sceneRevision));
        }

        try
        {
            var value = JsonSerializer.Deserialize(command.JsonValue, member.PropertyType, Serializer.JsonOptions);
            member.SetValue(target, value);
            nextRevision = checked(sceneRevision + 1);
            return new PlayRuntimeResult(true, null, Capture(root, nextRevision));
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or TargetInvocationException or
            InvalidOperationException or OverflowException)
        {
            nextRevision = sceneRevision;
            return new PlayRuntimeResult(false, "Invalid runtime property value.", Capture(root, sceneRevision));
        }
    }

    static PlayRuntimeNode CaptureNode(Node node) => new(node.Id, node.Name, node.IsActive,
        [.. node.Components.Select(CaptureComponent)], [.. node.Children.Select(CaptureNode)])
    {
        Properties = [.. NodeProperties.Select(property => property.Name == nameof(Node.Tags)
            ? Summary(property.Name, string.Join(", ", node.Tags)) : CaptureProperty(node, property))],
    };

    static PlayRuntimeComponent CaptureComponent(Component component) => new(component.Id,
        component.GetType().FullName ?? component.GetType().Name, component.IsActive,
        [.. component.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(property => property.GetMethod?.IsPublic == true && property.GetIndexParameters().Length == 0 &&
                property.Name != nameof(IdObject.Id) && !property.IsDefined(typeof(HideAttribute)) &&
                !property.IsDefined(typeof(JsonIgnoreAttribute)) && CanCapture(property.PropertyType))
            .Select(property => CaptureProperty(component, property))]);

    static PlayRuntimeProperty CaptureProperty(object target, PropertyInfo property)
    {
        try
        {
            var value = property.GetValue(target);
            if (!CanEdit(property.PropertyType))
            {
                return Summary(property.Name, value switch
                {
                    ICollection collection => collection.Count.ToString(CultureInfo.InvariantCulture),
                    null => "None",
                    _ => AssetSummary(property.PropertyType, value),
                });
            }
            return new PlayRuntimeProperty(property.Name, property.PropertyType.Name,
                JsonSerializer.Serialize(value, property.PropertyType, Serializer.JsonOptions),
                property.SetMethod?.IsPublic == true && CanEdit(property));
        }
        catch (Exception exception) when (exception is TargetInvocationException or InvalidOperationException or
            JsonException or ArgumentException or NotSupportedException)
        {
            return new PlayRuntimeProperty(property.Name, property.PropertyType.Name, "null", false);
        }
    }

    static PlayRuntimeProperty Summary(string name, string value) =>
        new(name, nameof(String), JsonSerializer.Serialize(value), false);

    static bool CanCapture(Type type) => CanEdit(type) || typeof(ICollection).IsAssignableFrom(type)
        || AssetReferenceType(type) is not null;

    static string AssetSummary(Type type, object value) =>
        AssetReferenceType(type)?.GetProperty(nameof(AssetReference<Asset>.AssetId))?.GetValue(value) is Guid id
        && id != Guid.Empty ? id.ToString() : "None";

    static Type? AssetReferenceType(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AssetReference<>))
            {
                return current;
            }
        }
        return null;
    }

    // GetProperty throws AmbiguousMatchException when a derived type hides a base property with `new`, so walk up instead.
    static PropertyInfo? FindProperty(Type type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var property = current.GetProperty(name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (property is not null)
            {
                return property;
            }
        }
        return null;
    }

    static object? Find(Node root, Guid objectId, Guid? componentId)
    {
        foreach (var node in Enumerate(root))
        {
            if (componentId is null && node.Id == objectId)
            {
                return node;
            }
            if (componentId is { } id && node.Id == objectId)
            {
                return node.Components.FirstOrDefault(component => component.Id == id);
            }
        }
        return null;
    }

    static IEnumerable<Node> Enumerate(Node root)
    {
        yield return root;
        foreach (var child in root.Children)
        {
            foreach (var nested in Enumerate(child))
            {
                yield return nested;
            }
        }
    }

    internal static IReadOnlySet<Type> ValueTypes => EditableTypes;

    static bool CanEdit(PropertyInfo property) => property.GetIndexParameters().Length == 0 &&
        property.Name != nameof(IdObject.Id) && CanEdit(property.PropertyType) &&
        (property.DeclaringType == typeof(Node) && NodeProperties.Any(candidate => candidate.Name == property.Name)
            || property.DeclaringType == typeof(Component) && property.Name == nameof(Component.IsActive)
            || !property.IsDefined(typeof(HideAttribute)) && !property.IsDefined(typeof(JsonIgnoreAttribute)));

    static bool CanEdit(Type type) => EditableTypes.Contains(type) || type.IsEnum;
}

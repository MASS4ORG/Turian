namespace Turian.Editor.Core;

/// <summary>What a reference field points at, which decides where its candidates come from.</summary>
public enum ReferenceKind
{
    /// <summary>An asset in the project catalog.</summary>
    Asset,

    /// <summary>A node in the open scene.</summary>
    Node,

    /// <summary>A component on a node in the open scene.</summary>
    Component,
}

/// <summary>
/// A <see cref="FormField"/> holding an asset reference or a direct node, component, or DataAsset reference.
/// </summary>
public sealed class ReferenceField
{
    readonly FormField source;

    ReferenceField(FormField source, ReferenceKind kind, Type targetType, bool isDirect = false)
    {
        this.source = source;
        Kind = kind;
        TargetType = targetType;
        IsDirect = isDirect;
    }

    /// <summary>
    /// Whether the member holds the referenced object itself rather than an id wrapper; it is written with
    /// <see cref="SetTarget"/>.
    /// </summary>
    public bool IsDirect { get; }

    /// <summary>Which registry the reference resolves against.</summary>
    public ReferenceKind Kind { get; }

    /// <summary>The type a candidate must be assignable to.</summary>
    public Type TargetType { get; }

    /// <summary>The required payload type for a typed DataAsset reference or direct DataAsset field.</summary>
    public Type? DataAssetPayloadType { get; private set; }

    /// <summary>The field's display label.</summary>
    public string Label => source.Label;

    /// <summary>Whether the member refuses writes.</summary>
    public bool IsReadOnly => source.IsReadOnly;

    /// <summary>The referenced asset or node id, or <see cref="Guid.Empty"/> when unset.</summary>
    public Guid CurrentId => source.GetValue() switch
    {
        null when IsDirect => PendingId(),
        null => Guid.Empty,
        Component component when IsDirect => component.Node?.Id ?? component.Id,
        IdObject value when IsDirect => value.Id,
        var value => IdOf(value),
    };

    /// <summary>Whether the reference points at nothing.</summary>
    public bool IsEmpty => CurrentId == Guid.Empty;

    /// <summary>
    /// Recognises asset reference wrappers and direct scene or DataAsset references.
    /// </summary>
    /// <param name="field">The field to classify.</param>
    /// <returns>A reference view over the field, or null.</returns>
    public static ReferenceField? TryCreate(FormField field)
    {
        ArgumentNullException.ThrowIfNull(field);

        // Typed subclasses are drawn as the AssetReference they extend.
        var type = field.ValueType;
        if (typeof(IdObject).IsAssignableFrom(type))
        {
            return TryCreateDirect(field);
        }
        return TryCreateAssetHandle(field, type);
    }

    static ReferenceField? TryCreateAssetHandle(FormField field, Type type)
    {
        Type? payloadType = null;
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(DataAssetReference<>))
            {
                payloadType = current.GetGenericArguments()[0];
            }

            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AssetReference<>))
            {
                type = current;
                break;
            }
        }

        if (!type.IsGenericType)
        {
            return TryCreateDirect(field);
        }

        var definition = type.GetGenericTypeDefinition();
        var argument = type.GetGenericArguments()[0];

        if (definition == typeof(AssetReference<>))
        {
            return new ReferenceField(field, ReferenceKind.Asset, argument) { DataAssetPayloadType = payloadType };
        }

        return null;
    }

    /// <summary>Whether the field holds a recognised reference.</summary>
    /// <param name="field">The field to classify.</param>
    /// <returns>True when <see cref="TryCreate"/> would succeed.</returns>
    public static bool IsReference(FormField field) => TryCreate(field) is not null;

    /// <summary>Points the reference at <paramref name="id"/>, replacing whatever it held.</summary>
    /// <param name="id">The asset or node id to reference.</param>
    /// <returns>True when the write succeeded.</returns>
    public bool Set(Guid id)
    {
        if (IsReadOnly)
        {
            return false;
        }

        // Assigning a fresh instance rather than mutating in place keeps undo and change notification
        // working the same way they do for every other field.
        var success = true;
        foreach (var field in source.Sources)
        {
            var value = Activator.CreateInstance(field.ValueType);
            if (value is null)
            {
                return false;
            }

            SetIdOn(value, id);
            success &= field.SetValue(value);
        }
        return success;
    }

    /// <summary>
    /// Points a direct reference at <paramref name="target"/>, replacing whatever it held, including an id
    /// whose target was missing.
    /// </summary>
    /// <param name="target">The object to reference, or null to clear.</param>
    /// <returns>True when the write succeeded.</returns>
    public bool SetTarget(object? target)
    {
        if (IsReadOnly || (target is not null && !TargetType.IsInstanceOfType(target)))
        {
            return false;
        }

        // A missing list element already reads as null, so clearing it drops only the pending id: the form sees
        // no change and the owner has to be told here.
        var pending = target is null && IsDirect && source.GetValue() is null && PendingId() != Guid.Empty;
        foreach (var field in source.Sources)
        {
            if (field.Target is not IdObject owner)
            {
                continue;
            }

            if (field.CollectionMember is { } list)
            {
                ObjectReferences.Forget(owner, list, field.CollectionIndex);
            }
            else
            {
                ObjectReferences.Forget(owner, field.Name);
            }
        }

        if (source.SetValue(target))
        {
            return true;
        }

        if (!pending)
        {
            return false;
        }

        foreach (var field in source.Sources)
        {
            field.Options.MutationNotifier?.Invoke(field.Target);
        }

        return true;
    }

    /// <summary>The id read from data for a direct reference whose target is not loaded, or empty.</summary>
    Guid PendingId()
    {
        if (source.Target is not IdObject owner)
        {
            return Guid.Empty;
        }

        var member = source.CollectionMember ?? source.Name;
        var index = source.CollectionMember is null ? 0 : source.CollectionIndex;
        return ObjectReferences.TryGetUnresolved(owner, member, out var ids) && index < ids.Length
            ? ids[index]
            : Guid.Empty;
    }

    /// <summary>Clears the reference.</summary>
    /// <returns>True when the write succeeded.</returns>
    public bool Clear() => IsDirect ? SetTarget(null) : Set(Guid.Empty);

    static ReferenceField? TryCreateDirect(FormField field)
    {
        var type = field.ValueType;
        if (!typeof(IdObject).IsAssignableFrom(type) || type.ContainsGenericParameters
            || !ObjectReferences.IsReferenceMember(type, allowSceneObjects: true))
        {
            return null;
        }

        var kind = typeof(DataAsset).IsAssignableFrom(type) ? ReferenceKind.Asset
            : typeof(Component).IsAssignableFrom(type) ? ReferenceKind.Component
            : ReferenceKind.Node;
        return new ReferenceField(field, kind, type, isDirect: true)
        {
            DataAssetPayloadType = kind == ReferenceKind.Asset ? type : null
        };
    }

    Guid IdOf(object value)
    {
        var name = nameof(AssetReference<Asset>.AssetId);
        return value.GetType().GetProperty(name)?.GetValue(value) is Guid id ? id : Guid.Empty;
    }

    void SetIdOn(object value, Guid id)
    {
        var name = nameof(AssetReference<Asset>.AssetId);
        value.GetType().GetProperty(name)?.SetValue(value, id);
    }
}

namespace Turian.Engine.Core;

/// <summary>Marks a class or record whose TypeId identifies a code-authored layer group.</summary>
public interface ILayerGroupKey;

/// <summary>Marks a class or record whose TypeId identifies a value belonging to a specific group.</summary>
// The group is checked by the constraint, not by a member.
// ReSharper disable once UnusedTypeParameter
public interface ILayerValueKey<TGroup> where TGroup : class, ILayerGroupKey;

/// <summary>Marks a class or record whose TypeId identifies a code-authored tag.</summary>
public interface ITagKey;

static class LayerKeyIdentity<T> where T : class
{
    static readonly Lazy<Guid> Identity = new(static () => TypeRegistry.GetIdOrThrow(typeof(T)));

    internal static Guid Id => Identity.Value;
}

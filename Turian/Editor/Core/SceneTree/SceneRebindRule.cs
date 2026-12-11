namespace Turian.Editor.Core;

/// <summary>Decides which open scenes a user-code load rebuilds.</summary>
static class SceneRebindRule
{
    /// <summary>
    /// A scene is rebuilt when it holds a <see cref="MissingComponent"/>, whose type may exist now, or a node or
    /// component of an unloaded user assembly, whose type the new assembly replaces.
    /// </summary>
    /// <param name="root">The open scene root.</param>
    public static bool NeedsRebind(Node root) =>
        CollectibleAssemblies.IsReleased(root.GetType())
        || root.Components.Any(static component =>
            component is MissingComponent || CollectibleAssemblies.IsReleased(component.GetType()))
        || root.Children.Any(NeedsRebind);
}

namespace Turian.Editor.Core;

/// <summary>Decides which open scenes a user-code load rebuilds.</summary>
static class SceneRebindRule
{
    /// <summary>
    /// A scene is rebuilt only when it holds a <see cref="MissingComponent"/> and no live user component. A live user
    /// component keeps the type of the assembly it was loaded with, and that type cannot be serialized after a swap.
    /// </summary>
    /// <param name="root">The open scene root.</param>
    public static bool NeedsRebind(Node root)
    {
        var components = AllComponents(root).ToArray();
        return components.Any(static component => component is MissingComponent)
            && components.All(static component => component is MissingComponent
                || component.GetType().Assembly == typeof(Component).Assembly);
    }

    static IEnumerable<Component> AllComponents(Node node)
    {
        foreach (var component in node.Components)
        {
            yield return component;
        }

        foreach (var child in node.Children)
        {
            foreach (var component in AllComponents(child))
            {
                yield return component;
            }
        }
    }
}

namespace Turian.Engine.Core;

/// <summary>Finds the scene nodes that stand for a skeleton's nodes.</summary>
[PublicAPI]
public static class SkeletonBinding
{
    /// <summary>
    /// Matches each skeleton node to the same-named child of its parent's match, so names repeated in different
    /// branches stay apart.
    /// </summary>
    /// <param name="root">The scene node standing for the model's root.</param>
    /// <param name="skeleton">The skeleton to match.</param>
    /// <returns>The scene node of each skeleton node, or null where the scene has none.</returns>
    public static Node?[] Bind(Node root, SkeletonAsset skeleton)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(skeleton);
        var bound = new Node?[skeleton.Names.Count];
        var taken = new HashSet<Node>();
        for (var i = 0; i < bound.Length; i++)
        {
            var parent = skeleton.Parents[i] < 0 ? root : bound[skeleton.Parents[i]];
            if (parent is null)
            {
                continue;
            }

            foreach (var child in parent.Children)
            {
                if (child.Name == skeleton.Names[i] && taken.Add(child))
                {
                    bound[i] = child;
                    break;
                }
            }
        }

        return bound;
    }
}

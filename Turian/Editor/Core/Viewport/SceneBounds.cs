namespace Turian.Editor.Core;

/// <summary>Measures what a node and its descendants draw, whether their components reference a mesh or a whole model.</summary>
public static class SceneBounds
{
    /// <summary>The union of the drawn bounds under <paramref name="node"/>, in the space <paramref name="space"/> maps world to.</summary>
    /// <param name="node">The node whose model components, and its descendants', are measured.</param>
    /// <param name="surfaces">Supplies the geometry bounds of components that reference a whole model.</param>
    /// <param name="space">The matrix from world space into the measuring space, or null to measure in world space.</param>
    /// <returns>The bounds, or <see cref="Bounds.Empty"/> when nothing under the node is drawn.</returns>
    public static Bounds Of(Node node, SceneSurfacePicker surfaces, Matrix4x4? space = null)
    {
        var union = Bounds.Empty;
        foreach (var component in Node.GetComponentsInChildren<ModelComponent>(node))
        {
            var local = ModelBoundsUtility.ComputeLocalBounds(component, loadModels: false, out _);
            if (component.Mesh is not { IsEmpty: false })
            {
                local = surfaces.LocalBounds(component.ModelAssetId);
            }

            var toSpace = component.Node!.GlobalTransform.Matrix4X4() * (space ?? Matrix4x4.Identity);
            union = union.Encapsulate(ModelBoundsUtility.ToWorldBounds(local, toSpace));
        }

        return union;
    }

    /// <summary>Whether a node is one of the roots or lies under one.</summary>
    public static bool IsWithin(Node? node, IReadOnlyCollection<Node> roots)
    {
        for (; node is not null; node = node.Parent)
        {
            if (roots.Contains(node))
            {
                return true;
            }
        }

        return false;
    }
}

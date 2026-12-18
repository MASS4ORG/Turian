namespace Turian.Engine.Core;

/// <summary>A render-time material swap on one model component: the scene itself is never changed.</summary>
/// <param name="Component">The component whose draws take the material.</param>
/// <param name="SubMesh">The component-relative submesh index to swap, or -1 for every submesh.</param>
/// <param name="Material">The material drawn in place of the component's own.</param>
public readonly record struct MaterialOverride(ModelComponent Component, int SubMesh, AssetReference<MaterialAsset> Material)
{
    /// <summary>The reference a draw of <paramref name="component"/>'s <paramref name="slot"/> resolves, with the swap applied.</summary>
    /// <param name="component">The component being drawn.</param>
    /// <param name="slot">The component-relative submesh index.</param>
    /// <param name="current">The component's own override for the slot, or null.</param>
    public AssetReference<MaterialAsset>? Apply(ModelComponent component, int slot, AssetReference<MaterialAsset>? current) =>
        ReferenceEquals(component, Component) && (SubMesh < 0 || SubMesh == slot) ? Material : current;
}

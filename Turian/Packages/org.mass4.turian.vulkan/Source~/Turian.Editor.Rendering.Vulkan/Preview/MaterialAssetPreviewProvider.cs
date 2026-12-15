namespace Turian.Editor.Core;

/// <summary>
/// Previews a <see cref="MaterialAsset"/> on <see cref="PreviewSphereMesh"/>, so lighting and normal maps show on a curved surface.
/// </summary>
[AssetPreview(typeof(MaterialAsset))]
public sealed class MaterialAssetPreviewProvider : IScenePreviewProvider
{
    static readonly Bounds SphereBounds = new(new(-0.5f, -0.5f, -0.5f), new(0.5f, 0.5f, 0.5f));

    /// <inheritdoc/>
    public AssetPreviewScene BuildPreview(Asset asset, Vulkan vulkan, AssetDatabase assets)
    {
        ArgumentNullException.ThrowIfNull(vulkan);
        if (asset is not MaterialAsset materialAsset)
        {
            return default;
        }

        var root = new Node { Name = "__AssetPreview" };

        var sphereNode = new Node { Name = "Sphere" };

#pragma warning disable CA2000
        sphereNode.AddComponent(new ModelComponent
        {
            ModelOverride = PreviewSphereMesh.Get(vulkan),
            Materials = [new AssetReference<MaterialAsset>(materialAsset.Id)],
        });
#pragma warning restore CA2000
        root.Children.Add(sphereNode);

        root.Children.Add(PreviewLighting.CreateLightNode());

        return new AssetPreviewScene(root, SphereBounds);
    }
}

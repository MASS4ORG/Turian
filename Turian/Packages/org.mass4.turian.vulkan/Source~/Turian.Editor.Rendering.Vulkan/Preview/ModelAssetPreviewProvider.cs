namespace Turian.Editor.Core;

/// <summary>
/// Previews a <see cref="ModelAsset"/> by rendering it lit by a single directional light, framed to
/// the union of its submesh bounds. A model with a skin or clips is previewed through its imported prefab, so it can
/// be posed.
/// </summary>
[AssetPreview(typeof(ModelAsset))]
public sealed class ModelAssetPreviewProvider : IScenePreviewProvider
{
    /// <inheritdoc/>
    public AssetPreviewScene BuildPreview(Asset asset, Vulkan vulkan, AssetDatabase assets)
    {
        ArgumentNullException.ThrowIfNull(vulkan);
        if (asset is not ModelAsset modelAsset)
        {
            return default;
        }

        var root = new Node { Name = "__AssetPreview" };

        var prefab = ModelAnimationPreview.IsRigged(assets, modelAsset.Id)
            ? ModelPlacement.CreatePrefabNode(assets, AssetIdFactory.Derive(modelAsset.Id, "prefab"), "Model")
            : null;
        var modelNode = prefab;
        if (modelNode is null)
        {
            modelNode = new Node { Name = "Model" };

#pragma warning disable CA2000
            modelNode.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(modelAsset.Id) });
#pragma warning restore CA2000
        }

        root.Children.Add(modelNode);

        root.Children.Add(PreviewLighting.CreateLightNode());

        // A posed prefab is measured once awake; loading the whole model would also fail for an animation-only file.
        var model = prefab is null ? modelAsset.GetContent(vulkan, assets) : null;
        var bounds = Bounds.Empty;
        if (model is not null)
        {
            foreach (var subMesh in model.SubMeshes)
            {
                bounds = bounds.Encapsulate(subMesh.Bounds);
            }
        }

        if (bounds.IsEmpty)
        {
            bounds = new Bounds(new(-0.5f), new(0.5f));
        }

        return new AssetPreviewScene(root, bounds);
    }
}

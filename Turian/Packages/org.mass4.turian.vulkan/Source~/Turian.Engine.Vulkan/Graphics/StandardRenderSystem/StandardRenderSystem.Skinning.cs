namespace Turian.Engine.Core;

/// <summary>Skinned models of the standard render system: each is drawn from its own posed vertices.</summary>
public partial class StandardRenderSystem
{
    SkinningPass? skinning;

    // Swaps in the posed view of a skinned component's model. Anything without a usable skin stays a static model.
    SkinnedInstance? Skin(ModelComponent component, ref VulkanModel model, Matrix4x4 modelMatrix, int start, int end,
        out Bounds bounds)
    {
        bounds = Bounds.Empty;
        if (component is not SkinnedModelComponent skinned || model.SkinBuffer is null || start >= end
            || !skinned.TryBind() || skinned.JointCount == 0)
        {
            return null;
        }

        skinning ??= new SkinningPass(vulkan, retired);
        var instance = skinning.Get(skinned, model);
        instance.SelectSubMeshes(start, end);
        model = instance.Model;
        bounds = ModelBoundsUtility.ToWorldBounds(skinned.ComputePosedBounds(), modelMatrix);
        return instance;
    }
}

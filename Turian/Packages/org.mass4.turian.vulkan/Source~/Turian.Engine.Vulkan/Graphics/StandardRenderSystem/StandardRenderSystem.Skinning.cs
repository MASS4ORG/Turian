namespace Turian.Engine.Core;

/// <summary>Skinned and morphed models of the standard render system: each is drawn from its own posed vertices.</summary>
public partial class StandardRenderSystem
{
    SkinningPass? skinning;

    // Swaps in the posed view of a deformed component's model. Without a usable skin or morph targets it stays static.
    SkinnedInstance? Skin(ModelComponent component, ref VulkanModel model, Matrix4x4 modelMatrix, int start, int end,
        out Bounds bounds)
    {
        bounds = Bounds.Empty;
        if (component is not SkinnedModelComponent skinned || model.DeformBuffer is null || start >= end)
        {
            return null;
        }

        var morphs = model.MorphsAt(start);
        var posed = model.IsSkinned && skinned.TryBind() && skinned.JointCount > 0;
        if (!posed && morphs is null)
        {
            return null;
        }

        var radius = morphs is null ? 0 : SkinnedInstance.MorphRadius(skinned, morphs);
        var local = posed ? skinned.ComputePosedBounds(radius) : Bounds.Empty;
        if (local.IsEmpty && morphs is not null)
        {
            for (var i = start; i < end; i++)
            {
                local = local.Encapsulate(model.SubMeshes[i].Bounds);
            }

            local = new Bounds(local.Min - new Vector3(radius), local.Max + new Vector3(radius));
        }

        skinning ??= new SkinningPass(vulkan, retired);
        var instance = skinning.Get(skinned, model, morphs);
        instance.SelectSubMeshes(start, end);
        model = instance.Model;
        bounds = ModelBoundsUtility.ToWorldBounds(local, modelMatrix);
        return instance;
    }
}

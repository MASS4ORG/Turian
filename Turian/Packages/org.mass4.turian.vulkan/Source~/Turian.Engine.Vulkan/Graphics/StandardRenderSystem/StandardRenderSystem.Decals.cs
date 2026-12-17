namespace Turian.Engine.Core;

public partial class StandardRenderSystem
{
    /// <summary>
    /// Fills <paramref name="decals"/> with the scene's decals from the last <see cref="Prepare"/> whose material carries a
    /// decal program, in scene order. A decal whose material or node is missing is skipped.
    /// </summary>
    /// <param name="decals">The list to fill; it is cleared first.</param>
    internal void CollectDecals(List<DecalDraw> decals)
    {
        decals.Clear();
        foreach (var decal in renderList.Decals)
        {
            if (OverrideMaterial(decal.Material) is not { DecalProgram: not null } material
                || decal.Node?.GlobalTransform.Matrix4X4() is not { } world)
            {
                continue;
            }

            decals.Add(new DecalDraw(material, world));
        }
    }
}

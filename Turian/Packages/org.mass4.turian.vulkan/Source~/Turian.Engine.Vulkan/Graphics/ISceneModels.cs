namespace Turian.Engine.Core;

/// <summary>One submesh an <see cref="ISceneModels"/> draws with its component's transform.</summary>
/// <param name="Key">Identifies the draw across frames; no two draws of a frame share it.</param>
/// <param name="Model">The model drawn, which several draws may share.</param>
/// <param name="SubMesh">The submesh drawn.</param>
/// <param name="Bounds">The box in the component's space that holds everything drawn; empty never culls.</param>
/// <param name="Custom">The instance's custom shader values.</param>
/// <param name="Version">Changes whenever what the shadow maps show of the draw does.</param>
/// <param name="Material">The material of this draw, or null for <see cref="ISceneModels.Material"/>.</param>
/// <param name="CastShadows">False leaves this draw out of shadow maps.</param>
/// <param name="Instances">
/// Instances to draw in place of the component's transform, which only <paramref name="Material"/>'s vertex stage can
/// read, so the source also returns true from <see cref="ISceneModels.VerticesNeedMaterial"/>.
/// </param>
/// <param name="FirstInstance">The first instance drawn of <paramref name="Instances"/>.</param>
/// <param name="InstanceCount">How many instances of <paramref name="Instances"/> are drawn.</param>
[PublicAPI]
public readonly record struct SceneDraw(
    object Key, VulkanModel Model, int SubMesh, Bounds Bounds, Vector4 Custom, int Version,
    MaterialAsset? Material = null, bool CastShadows = true, SceneInstances? Instances = null, int FirstInstance = 0,
    int InstanceCount = 0);

/// <summary>
/// The draws of an <see cref="ISceneModelSource"/> in one view. It owns their GPU resources, and is disposed once its
/// component is no longer drawn and no frame in flight can read them.
/// </summary>
[PublicAPI]
public interface ISceneModels : IDisposable
{
    /// <summary>
    /// The material of the models of the latest <see cref="Prepare"/>, or null for the default one; the component's own
    /// overrides win. It needs a unique id, and its owner invalidates that id's cache entry when it replaces it.
    /// </summary>
    MaterialAsset? Material { get; }

    /// <summary>
    /// Whether the models only make sense with <see cref="Material"/>'s vertex stage, so overrides are ignored and they
    /// write no motion vectors.
    /// </summary>
    bool VerticesNeedMaterial => false;

    /// <summary>Lists what to draw this frame, once before the main, depth and shadow draws are built.</summary>
    /// <param name="frame">The scene and camera being rendered; its command buffer is outside any render pass.</param>
    /// <param name="draws">An empty list to fill; a model must belong to this instance alone.</param>
    /// <param name="retire">Queues resources for disposal after the last frame that uses them.</param>
    void Prepare(in FrameInfo frame, List<SceneDraw> draws, Action<IDisposable> retire);
}

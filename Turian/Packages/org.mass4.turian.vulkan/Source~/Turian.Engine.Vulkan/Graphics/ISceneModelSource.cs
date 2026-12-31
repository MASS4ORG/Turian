namespace Turian.Engine.Core;

/// <summary>A <see cref="ModelComponent"/> that draws procedural models chosen separately for every view.</summary>
[PublicAPI]
public interface ISceneModelSource
{
    /// <summary>Creates the state one renderer draws this source with; the renderer disposes it.</summary>
    /// <param name="vulkan">The device the renderer draws on.</param>
    ISceneModels CreateView(Vulkan vulkan);
}

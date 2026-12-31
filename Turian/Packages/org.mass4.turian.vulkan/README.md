# Vulkan renderer

The render backend of Turian games: Vulkan device, swapchain, render systems, GPU asset caches, the GLFW window and window input. New projects install it; the [UI](../org.mass4.turian.ui/) and [GPU occlusion culling](../org.mass4.turian.hzb/) bricks depend on it.

The brick is `clientOnly`: a server build profile leaves it out, along with every brick depending on it, and the game then runs the engine's headless player. Without it a game has no window, GPU or native graphics library.

Its types keep the `Turian.Engine.Core` namespace. Scene components reach the GPU only through `IRenderDevice`; the brick's player registers `Vulkan` as that service.

`LineRenderer`, `TrailRenderer` and `WorldTextComponent` are headless-safe Core components. The renderer builds their camera-facing geometry per view and owns the GPU buffers, sampler descriptors and text images. Ribbons support width curves, linear RGBA gradients, stretch/tile textures and world/local coordinates. Text uses a signed-distance-field shader and remains depth-tested against scene geometry; the [world text](../org.mass4.turian.text/) brick supplies its fonts. Both the standalone player and Studio use this path; Example 12's physics lab demonstrates it.

## Build

Sources are under `Source~/Turian.Engine.Vulkan`, with shaders compiled by `./build.sh compile-shaders`. The solution build copies the library into `Precast~/lib`.

`Source~/Turian.Editor.Rendering.Vulkan` is the editor side: the `IEditorRenderBackend` the Studio and command line discover, offscreen scene captures, and the model, material and texture preview providers behind asset thumbnails. It ships beside the Studio and command line rather than in `Precast~/editor`, so projects that leave the brick out keep their editor previews. Editor Core and the command line never name Vulkan types, so a different render backend supplies its own `Turian.Editor.Rendering.*` assembly instead.

# Turian Editor Rendering Vulkan

The Vulkan backend for the Studio and CLI editor. It gives them the Vulkan device, offscreen scene captures and asset thumbnails. The `Preview` subfolder holds the preview providers for textures, materials and models.

Key types: `VulkanEditorRenderBackend`, `VulkanSceneCapture`, `VulkanThumbnailRenderer`, `IEditorRenderBackend`

Depends on [Editor Core](../../../../Editor/Core/) and [Turian Engine Vulkan](../Turian.Engine.Vulkan/). The project ships beside the Studio and CLI, not in the brick's `Precast~/editor` folder. Engine rendering code does not belong here.

namespace Turian.Editor.Core;

static class ModelAssetFormatExtensions
{
    static readonly IReadOnlyDictionary<string, ModelAssetFormat> Formats = new Dictionary<string, ModelAssetFormat>(StringComparer.Ordinal)
    {
        [".OBJ"] = ModelAssetFormat.Obj,
        [".FBX"] = ModelAssetFormat.Fbx,
        [".GLTF"] = ModelAssetFormat.Gltf,
        [".GLB"] = ModelAssetFormat.Glb,
        [".DAE"] = ModelAssetFormat.Dae,
        [".BLEND"] = ModelAssetFormat.Blend,
    };

    public static ModelAssetFormat FromFilePath(string filePath) =>
        Formats.GetValueOrDefault(Path.GetExtension(filePath).ToUpperInvariant(), ModelAssetFormat.Unknown);
}

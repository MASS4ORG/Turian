namespace Turian.Engine.Core;

public static partial class GltfModelReader
{
    static bool IsSkinned(JsonElement primitive) =>
        primitive.GetProperty("attributes").TryGetProperty("JOINTS_0", out _);

    static void ReadSkin(JsonElement root, JsonElement attributes, ReadOnlyMemory<byte>[] buffers,
        Span<SkinVertex> skin)
    {
        var joints = Attribute(root, attributes, "JOINTS_0", 4, skin.Length, buffers)!.Value;
        if (Attribute(root, attributes, "WEIGHTS_0", 4, skin.Length, buffers) is not { } weights)
        {
            throw new InvalidDataException("glTF JOINTS_0 requires WEIGHTS_0.");
        }

        if (joints.ComponentType is not (5121 or 5123) || joints.Normalized)
        {
            throw new InvalidDataException("glTF JOINTS_0 must contain UNSIGNED_BYTE or UNSIGNED_SHORT VEC4 values.");
        }

        if (weights.ComponentType != 5126 && !(weights.Normalized && weights.ComponentType is 5121 or 5123))
        {
            throw new InvalidDataException("glTF WEIGHTS_0 must contain FLOAT or normalized unsigned VEC4 values.");
        }

        // shortcut: JOINTS_1/WEIGHTS_1 and up are ignored, add a second influence set when a model needs eight.
        for (var i = 0; i < skin.Length; i++)
        {
            var index = joints.Vector(i);
            var weight = Vector4.Max(weights.Vector(i), Vector4.Zero);
            var sum = weight.X + weight.Y + weight.Z + weight.W;
            skin[i] = sum > 0 && float.IsFinite(sum)
                ? new SkinVertex(
                    SkinVertex.Pack((ushort)index.X, (ushort)index.Y, (ushort)index.Z, (ushort)index.W), weight / sum)
                : new SkinVertex(0, Vector4.UnitX);
        }
    }
}

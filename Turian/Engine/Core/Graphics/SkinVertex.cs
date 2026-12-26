namespace Turian.Engine.Core;

/// <summary>The joints that move one vertex, stored beside its <see cref="Vertex"/>.</summary>
/// <param name="Joints">Four indices into <see cref="SkinAsset.Joints"/>, sixteen bits each, the first in the low bits.</param>
/// <param name="Weights">The influence of each joint, adding up to one.</param>
[StructLayout(LayoutKind.Sequential)]
[PublicAPI]
public readonly record struct SkinVertex(ulong Joints, Vector4 Weights)
{
    /// <summary>Packs four joint indices into the form <see cref="Joints"/> stores.</summary>
    public static ulong Pack(ushort a, ushort b, ushort c, ushort d) =>
        a | ((ulong)b << 16) | ((ulong)c << 32) | ((ulong)d << 48);
}

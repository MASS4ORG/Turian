namespace Turian.Engine.Core;

/// <summary>
/// A decal program a shader graph compiled to SPIR-V at bake time. The decal pass draws the material's box with it and
/// blends the result over the scene; the runtime never compiles shader source.
/// </summary>
/// <param name="Vertex">SPIR-V of the vertex stage, which places the box corners, compiled from <c>decalVsMain</c>.</param>
/// <param name="Fragment">SPIR-V of the fragment stage, which reads the scene depth, compiled from <c>decalPsMain</c>; both use the SPIR-V entry point <c>main</c>.</param>
public sealed record DecalProgram(byte[] Vertex, byte[] Fragment);

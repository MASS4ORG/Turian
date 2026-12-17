namespace Turian.Editor.Core;

/// <summary>
/// A shared UV sphere of radius 0.5, used as the display surface for the material preview. Built on demand and cached
/// per Vulkan device, like <see cref="PreviewQuadMesh"/>. Winding matches the quad, so both face the preview camera alike.
/// </summary>
public static class PreviewSphereMesh
{
    const int Rings = 24;
    const int Segments = 32;
    const float Radius = 0.5f;

    static readonly ConcurrentDictionary<long, VulkanModel> Cache = new();

    /// <summary>Gets the shared sphere model for <paramref name="vulkan"/>, building it if needed.</summary>
    public static VulkanModel Get(Vulkan vulkan)
    {
        ArgumentNullException.ThrowIfNull(vulkan);

        return Cache.GetOrAdd(vulkan.Device.Id, static (_, v) => Build(v), vulkan);
    }

    static VulkanModel Build(Vulkan vulkan)
    {
        var vertices = new Vertex[(Rings + 1) * (Segments + 1)];
        for (var ring = 0; ring <= Rings; ring++)
        {
            var theta = MathF.PI * ring / Rings;
            for (var segment = 0; segment <= Segments; segment++)
            {
                var phi = 2f * MathF.PI * segment / Segments;
                var normal = new Vector3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Cos(theta), MathF.Sin(theta) * MathF.Sin(phi));
                var tangent = new Vector3(-MathF.Sin(phi), 0f, MathF.Cos(phi));
                vertices[ring * (Segments + 1) + segment] = new(normal * Radius, Vector3.One)
                {
                    Normal = normal,
                    Uv = new((float)segment / Segments, (float)ring / Rings),
                    Tangent = new(tangent, 1f),
                };
            }
        }

        var indices = new uint[Rings * Segments * 6];
        var k = 0;
        for (var ring = 0; ring < Rings; ring++)
        {
            for (var segment = 0; segment < Segments; segment++)
            {
                var a = (uint)(ring * (Segments + 1) + segment);
                var b = a + Segments + 1;
                indices[k++] = a;
                indices[k++] = b;
                indices[k++] = b + 1;
                indices[k++] = a;
                indices[k++] = b + 1;
                indices[k++] = a + 1;
            }
        }

        var builder = new ModelBuilder { Vertices = vertices, Indices = indices };

        return new VulkanModel(vulkan, builder);
    }
}

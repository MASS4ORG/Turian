// Slang port of overlay.vert and overlay.frag. The vertex stage draws a fullscreen triangle from the vertex index alone;
// the fragment stage converts premultiplied sRGB to straight linear colour for fixed-function alpha blending.

struct SourceEncoding {
    int premultipliedSrgb;
};

[[vk::binding(0, 0)]] Sampler2D<float4> uSource;
[[vk::push_constant]] ConstantBuffer<SourceEncoding> source;

struct VertexOutput {
    [[vk::location(0)]] float2 vUv;
    float4 position : SV_Position;
};

struct FragmentInput {
    [[vk::location(0)]] float2 vUv;
};

// Verts (-1,-1), (3,-1), (-1,3) cover the screen; uv (0,0),(2,0),(0,2) covers [0,1]^2.
// Vulkan NDC y points down and framebuffer row 0 is at y = -1, so uv.y maps straight onto the source's top-left rows.
[shader("vertex")]
VertexOutput vsMain(uint vertexIndex : SV_VulkanVertexID) {
    VertexOutput output;
    output.vUv = float2((vertexIndex << 1) & 2, vertexIndex & 2);
    output.position = float4(output.vUv * 2.0 - 1.0, 0.0, 1.0);
    return output;
}

float4 straightLinear(float4 color) {
    if (source.premultipliedSrgb == 0) return color;
    if (color.a == 0.0) return float4(0.0);
    float3 rgb = clamp(color.rgb / color.a, 0.0, 1.0);
    float3 linear = select(rgb <= 0.04045, rgb / 12.92, pow((rgb + 0.055) / 1.055, float3(2.4)));
    return float4(linear, color.a);
}

[shader("fragment")]
float4 psMain(FragmentInput input) : SV_Target0 {
    return straightLinear(uSource.Sample(input.vUv));
}

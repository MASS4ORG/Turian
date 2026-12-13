// Slang port of worldui.vert and worldui.frag. A world-space UI panel: a unit quad on the local XY plane, centred at
// the origin, spanning [-0.5, 0.5]. The push-constant model matrix places it; the global UBO supplies the camera.
// UVs have origin top-left to match the straight-alpha RGBA texture the CPU-Skia backend uploads.
// The fragment stage discards fully transparent texels so the depth buffer is not written where the panel shows nothing.

struct GlobalUbo {
    column_major float4x4 projection;
    column_major float4x4 view;
};

// Both stages share one push block: model at offset 0 (vertex), premultipliedSrgb at offset 64 (fragment).
struct PanelPush {
    column_major float4x4 model;
    int premultipliedSrgb;
};

[[vk::binding(0, 0)]] ConstantBuffer<GlobalUbo> ubo;
[[vk::binding(0, 1)]] Sampler2D<float4> uPanel;
[[vk::push_constant]] ConstantBuffer<PanelPush> push;

struct VertexOutput {
    [[vk::location(0)]] float2 vUv;
    float4 position : SV_Position;
};

struct FragmentInput {
    [[vk::location(0)]] float2 vUv;
};

// Two triangles, 6 vertices, indexed by the vertex ID alone.
static const float2 kCorners[6] = {
    float2(-0.5, -0.5), float2( 0.5, -0.5), float2( 0.5,  0.5),
    float2(-0.5, -0.5), float2( 0.5,  0.5), float2(-0.5,  0.5)
};

[shader("vertex")]
VertexOutput vsMain(uint vertexIndex : SV_VulkanVertexID) {
    float2 corner = kCorners[vertexIndex];

    // Panel-local axes: +x right, +y up. UV origin is top-left, so v = 0 at +y.
    VertexOutput output;
    output.vUv = float2(corner.x + 0.5, corner.y + 0.5);
    output.position = mul(ubo.projection, mul(ubo.view, mul(push.model, float4(corner, 0.0, 1.0))));
    return output;
}

float4 straightLinear(float4 color) {
    if (push.premultipliedSrgb == 0) return color;
    float3 rgb = clamp(color.rgb / color.a, 0.0, 1.0);
    float3 linear = select(rgb <= 0.04045, rgb / 12.92, pow((rgb + 0.055) / 1.055, float3(2.4)));
    return float4(linear, color.a);
}

[shader("fragment")]
float4 psMain(FragmentInput input) : SV_Target0 {
    float4 c = uPanel.Sample(input.vUv);
    if (c.a < 0.004) discard;
    return straightLinear(c);
}

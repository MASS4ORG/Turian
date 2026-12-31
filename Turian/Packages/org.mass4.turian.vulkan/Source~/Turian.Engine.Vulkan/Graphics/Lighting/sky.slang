// Draws the environment behind the scene: a full-screen triangle at the far plane, depth tested and not
// written, alpha 1 as coverage. It samples the environment's source cube, which already holds the rotation.
// Set 0: binding 0 = source cube; 1 = linear sampler. Push constants (72 bytes): inverse of view * projection,
// float intensity (the same factor lighting.environment.x applies), float depth of the far plane (0 or 1).

struct SkyPush {
    column_major float4x4 inverseViewProjection;
    float intensity;
    float farDepth;
};

[[vk::push_constant]] ConstantBuffer<SkyPush> push;
[[vk::binding(0, 0)]] TextureCube<float4> sky;
[[vk::binding(1, 0)]] SamplerState skySampler;

struct SkyVertex {
    [[vk::location(0)]] float2 ndc;
    float4 position : SV_Position;
};

[shader("vertex")]
SkyVertex vsMain(uint vertex : SV_VulkanVertexID) {
    SkyVertex output;
    output.ndc = float2(float((vertex << 1) & 2), float(vertex & 2)) * 2.0 - 1.0;
    output.position = float4(output.ndc, push.farDepth, 1.0);
    return output;
}

[shader("fragment")]
float4 psMain(SkyVertex input) : SV_Target0 {
    float4 near = mul(push.inverseViewProjection, float4(input.ndc, 1.0 - push.farDepth, 1.0));
    float4 far = mul(push.inverseViewProjection, float4(input.ndc, push.farDepth, 1.0));
    // Without dividing: the far point is at infinity (w = 0) in a reversed perspective view.
    float3 direction = far.xyz * near.w - near.xyz * far.w;
    return float4(sky.SampleLevel(skySampler, direction, 0.0).rgb * push.intensity, 1.0);
}

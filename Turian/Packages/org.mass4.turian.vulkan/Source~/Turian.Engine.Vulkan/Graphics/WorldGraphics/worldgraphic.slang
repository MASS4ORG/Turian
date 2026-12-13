// Slang port of worldgraphic.vert and worldgraphic.frag. Matrices are column_major (see standardShader.slang).

struct GlobalUbo {
    column_major float4x4 projection;
    column_major float4x4 view;
};

struct SdfPush {
    int sdf;
};

[[vk::binding(0, 0)]] ConstantBuffer<GlobalUbo> ubo;
[[vk::binding(0, 1)]] Sampler2D<float4> image;
[[vk::push_constant]] ConstantBuffer<SdfPush> push;

struct VertexInput {
    [[vk::location(0)]] float3 position;
    [[vk::location(1)]] float4 color;
    [[vk::location(2)]] float2 uv;
};

struct VertexOutput {
    [[vk::location(0)]] float4 vColor;
    [[vk::location(1)]] float2 vUv;
    float4 position : SV_Position;
};

struct FragmentInput {
    [[vk::location(0)]] float4 vColor;
    [[vk::location(1)]] float2 vUv;
};

[shader("vertex")]
VertexOutput vsMain(VertexInput input) {
    VertexOutput output;
    output.vColor = input.color;
    output.vUv = input.uv;
    output.position = mul(ubo.projection, mul(ubo.view, float4(input.position, 1.0)));
    return output;
}

[shader("fragment")]
float4 psMain(FragmentInput input) : SV_Target0 {
    float4 sampleColor = image.Sample(input.vUv);
    if (push.sdf != 0) {
        float edge = max(fwidth(sampleColor.a), 1.0 / 255.0);
        sampleColor = float4(1.0, 1.0, 1.0, smoothstep(0.5 - edge, 0.5 + edge, sampleColor.a));
    }
    float4 outColor = input.vColor * sampleColor;
    if (outColor.a <= 0.001) discard;
    return outColor;
}

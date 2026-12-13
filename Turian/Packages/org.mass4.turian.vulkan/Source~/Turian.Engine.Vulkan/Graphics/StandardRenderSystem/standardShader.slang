// Slang port of standardShader.vert and standardShader.frag, the PBR forward shader with the same bindings and
// locations. The matrices are annotated column_major: Slangc.NET 2026.19 then emits the RowMajor SPIR-V decoration the
// renderer was verified against. Its default is ColMajor, and the keyword meaning differs between Slang releases,
// so the layout is pinned here rather than left to the compiler default.

static const int uboLights = 10;
static const int uboDirectionalLights = 4;
static const float PI = 3.14159265359;

struct PointLight {
    float4 position;
    float4 color;
};

struct DirectionalLight {
    float4 direction; // xyz = direction the light travels, normalized
    float4 color;     // rgb = color, w = intensity; zero intensity disables the slot
};

struct GlobalUbo {
    column_major float4x4 projection;
    column_major float4x4 view;
    float4 front;
    float4 ambientColor;
    PointLight pointLights[uboLights];
    DirectionalLight directionalLights[uboDirectionalLights];
};

struct PbrMaterial {
    float4 baseColorFactor;
    float4 emissiveFactor; // xyz emissive, w padding
    float metallicFactor;
    float roughnessFactor;
    float occlusionStrength;
    float flipGreenChannel;
    float4 alpha;          // x = mask cutoff, 0 = never discard
};

struct InstanceData {
    column_major float4x4 model;
    column_major float4x4 normal; // normal[3][3] carries the render layer's mask bits
    float4 color;
    float4 custom;
};

[[vk::binding(0, 0)]] ConstantBuffer<GlobalUbo> ubo;
[[vk::binding(0, 1)]] ConstantBuffer<PbrMaterial> mat;
[[vk::binding(1, 1)]] Sampler2D<float4> baseColorTex;
[[vk::binding(2, 1)]] Sampler2D<float4> metallicRoughnessTex; // glTF: G=roughness, B=metallic
[[vk::binding(3, 1)]] Sampler2D<float4> normalTex;
[[vk::binding(4, 1)]] Sampler2D<float4> occlusionTex;         // R channel
[[vk::binding(5, 1)]] Sampler2D<float4> emissiveTex;
[[vk::binding(0, 2)]] StructuredBuffer<InstanceData> instances;

struct VertexInput {
    [[vk::location(0)]] float3 position;
    [[vk::location(1)]] float3 color;
    [[vk::location(2)]] float3 normal;
    [[vk::location(3)]] float2 uv;
    [[vk::location(4)]] float4 tangent;
};

struct VertexOutput {
    [[vk::location(0)]] float3 fragColor;
    [[vk::location(1)]] float3 fragPosWorld;
    [[vk::location(2)]] float3 fragNormalWorld;
    [[vk::location(3)]] float2 fragUv;
    [[vk::location(4)]] float3 fragTangentWorld;
    [[vk::location(5)]] float3 fragBitangentWorld;
    [[vk::location(6)]] nointerpolation float4 fragInstanceColor;
    [[vk::location(7)]] nointerpolation float4 fragCustomData;
    [[vk::location(8)]] nointerpolation uint fragLayerMask;
    float4 position : SV_Position;
};

struct FragmentInput {
    [[vk::location(0)]] float3 fragColor;
    [[vk::location(1)]] float3 fragPosWorld;
    [[vk::location(2)]] float3 fragNormalWorld;
    [[vk::location(3)]] float2 fragUv;
    [[vk::location(4)]] float3 fragTangentWorld;
    [[vk::location(5)]] float3 fragBitangentWorld;
    [[vk::location(6)]] nointerpolation float4 fragInstanceColor;
    [[vk::location(7)]] nointerpolation float4 fragCustomData;
    [[vk::location(8)]] nointerpolation uint fragLayerMask;
};

// Direction transform by the upper 3x3 of a 4x4, equal to GLSL mat3(m) * v.
float3 transformDirection(float4x4 m, float3 v) {
    return mul(m, float4(v, 0.0)).xyz;
}

[shader("vertex")]
VertexOutput vsMain(VertexInput input, uint instanceIndex : SV_VulkanInstanceID) {
    // gl_InstanceIndex equivalent: includes the draw's first instance. Plain SV_InstanceID does not (it is relative).
    InstanceData inst = instances[instanceIndex];

    VertexOutput output;
    float4 positionWorld = mul(inst.model, float4(input.position, 1.0));
    output.position = mul(ubo.projection, mul(ubo.view, positionWorld));

    output.fragNormalWorld = normalize(transformDirection(inst.normal, input.normal));

    // Geometry without tangents carries a zero tangent; normalizing it would produce NaN.
    float3 tangentWorld = transformDirection(inst.normal, input.tangent.xyz);
    float tangentLength = length(tangentWorld);
    output.fragTangentWorld = tangentLength > 1e-6 ? tangentWorld / tangentLength : float3(0.0);
    output.fragBitangentWorld = cross(output.fragNormalWorld, output.fragTangentWorld) * input.tangent.w;

    output.fragPosWorld = positionWorld.xyz;
    output.fragUv = input.uv;
    output.fragColor = input.color;
    output.fragInstanceColor = inst.color;
    output.fragCustomData = inst.custom;
    output.fragLayerMask = asuint(inst.normal[3][3]);
    return output;
}

float3 fresnelSchlick(float cosTheta, float3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

float distributionGGX(float3 N, float3 H, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    float denom = NdotH2 * (a2 - 1.0) + 1.0;
    return a2 / (PI * denom * denom);
}

float geometrySchlickGGX(float NdotV, float roughness) {
    // Direct-lighting remapping (k = (r+1)^2 / 8).
    float r = roughness + 1.0;
    float k = (r * r) / 8.0;
    return NdotV / (NdotV * (1.0 - k) + k);
}

float geometrySmith(float3 N, float3 V, float3 L, float roughness) {
    return geometrySchlickGGX(max(dot(N, V), 0.0), roughness)
         * geometrySchlickGGX(max(dot(N, L), 0.0), roughness);
}

// One Cook-Torrance evaluation, shared by every light type.
float3 shade(float3 N, float3 V, float3 L, float3 albedo, float metallic, float roughness, float3 F0, float3 radiance) {
    float3 H = normalize(V + L);

    float NDF = distributionGGX(N, H, roughness);
    float G = geometrySmith(N, V, L, roughness);
    float3 F = fresnelSchlick(max(dot(H, V), 0.0), F0);

    float3 numerator = NDF * G * F;
    float denom = 4.0 * max(dot(N, V), 0.0) * max(dot(N, L), 0.0) + 1e-4;
    float3 specular = numerator / denom;

    float3 kS = F;
    float3 kD = (float3(1.0) - kS) * (1.0 - metallic);

    float NdotL = max(dot(N, L), 0.0);
    return (kD * albedo / PI + specular) * radiance * NdotL;
}

float3 sampleNormal(float3 N, float3 T, float3 B, float2 uv) {
    // The flat default normal map samples to (0,0), so this branchless path falls back to the geometric normal.
    float2 xy = normalTex.Sample(uv).xy * 2.0 - 1.0;

    // DirectX-convention maps store the green channel inverted; the flip happens here.
    if (mat.flipGreenChannel > 0.5) xy.y = -xy.y;

    // Z is reconstructed: BC5 stores only two channels.
    float z = sqrt(clamp(1.0 - dot(xy, xy), 0.0, 1.0));
    float3 n = float3(xy, z);

    if (length(T) < 1e-4) return normalize(N);
    return normalize(T * n.x + B * n.y + N * n.z);
}

[shader("fragment")]
float4 psMain(FragmentInput input) : SV_Target0 {
    float4 baseColorSample = baseColorTex.Sample(input.fragUv) * mat.baseColorFactor * input.fragInstanceColor;
    // Mask materials cut out below the cutoff before any lighting; other modes carry zero and never discard.
    if (mat.alpha.x > 0.0 && baseColorSample.a < mat.alpha.x) discard;
    float3 albedo = baseColorSample.rgb * input.fragColor;

    float3 mrSample = metallicRoughnessTex.Sample(input.fragUv).rgb;
    float metallic = mrSample.b * mat.metallicFactor;
    float roughness = clamp(mrSample.g * mat.roughnessFactor, 0.04, 1.0);

    float ao = lerp(1.0, occlusionTex.Sample(input.fragUv).r, mat.occlusionStrength);
    float3 emissive = emissiveTex.Sample(input.fragUv).rgb * mat.emissiveFactor.rgb;

    float3 N = sampleNormal(input.fragNormalWorld, input.fragTangentWorld, input.fragBitangentWorld, input.fragUv);
    float3 V = normalize(-ubo.front.xyz);

    // F0 = 0.04 for dielectrics, baseColor for metals.
    float3 F0 = lerp(float3(0.04), albedo, metallic);

    float3 Lo = float3(0.0);

    for (int i = 0; i < uboLights; i++) {
        PointLight light = ubo.pointLights[i];
        if ((asuint(light.position.w) & input.fragLayerMask) == 0u) continue;
        float3 toLight = light.position.xyz - input.fragPosWorld;
        float distSq = dot(toLight, toLight);
        float attenuation = 1.0 / max(distSq, 1e-4);

        if (attenuation * light.color.w < 0.01) continue;

        float3 radiance = light.color.rgb * light.color.w * attenuation;
        Lo += shade(N, V, toLight * rsqrt(distSq), albedo, metallic, roughness, F0, radiance);
    }

    // Directional light does not attenuate: the sun reaches every surface at the same strength.
    for (int i = 0; i < uboDirectionalLights; i++) {
        DirectionalLight light = ubo.directionalLights[i];
        if ((asuint(light.direction.w) & input.fragLayerMask) == 0u) continue;
        if (light.color.w < 1e-4) continue;

        float3 L = normalize(-light.direction.xyz);
        Lo += shade(N, V, L, albedo, metallic, roughness, F0, light.color.rgb * light.color.w);
    }

    float3 ambient = ubo.ambientColor.rgb * ubo.ambientColor.w * albedo * ao;
    float3 color = ambient + Lo + emissive;

    // Reinhard tonemap; the sRGB swapchain handles final encoding.
    color = color / (color + float3(1.0));
    return float4(color, baseColorSample.a);
}

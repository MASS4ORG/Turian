// Poses the vertices of a skinned mesh into an ordinary vertex buffer. Vertices are read and written as raw words,
// because the tightly packed C# Vertex layout does not follow std430 struct rules.

struct Joint {
    column_major float4x4 m; // pinned as in standardShader.slang
};

struct Push {
    uint first;
    uint count;
    uint jointCount;
    uint stride;   // words per vertex
    uint position; // word offsets within a vertex
    uint normal;
    uint tangent;
};

static const uint skinStride = 6; // four 16-bit joint indices in two words, then four weights

[[vk::binding(0, 0)]] StructuredBuffer<uint> source;
[[vk::binding(1, 0)]] StructuredBuffer<uint> skin;
[[vk::binding(2, 0)]] RWStructuredBuffer<uint> posed;
[[vk::binding(3, 0)]] StructuredBuffer<Joint> joints;
[[vk::push_constant]] Push push;

float3 load(uint at) {
    return float3(asfloat(source[at]), asfloat(source[at + 1]), asfloat(source[at + 2]));
}

void store(uint at, float3 value) {
    posed[at] = asuint(value.x);
    posed[at + 1] = asuint(value.y);
    posed[at + 2] = asuint(value.z);
}

float3 direction(float4x4 m, float3 v) {
    float3 moved = mul(m, float4(v, 0.0)).xyz;
    float lengthSquared = dot(moved, moved);
    return lengthSquared > 0.0 ? moved * rsqrt(lengthSquared) : v;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID) {
    if (id.x >= push.count) {
        return;
    }

    uint vertex = push.first + id.x;
    uint at = vertex * push.stride;
    uint influence = vertex * skinStride;
    float4 weights = float4(asfloat(skin[influence + 2]), asfloat(skin[influence + 3]),
                            asfloat(skin[influence + 4]), asfloat(skin[influence + 5]));
    // A rigid vertex of a skinned model has no weights and stays where it is.
    if (dot(weights, float4(1.0)) <= 0.0) {
        return;
    }

    uint low = skin[influence];
    uint high = skin[influence + 1];
    uint last = push.jointCount - 1;
    float4x4 blend = joints[min(low & 0xffff, last)].m * weights.x
                   + joints[min(low >> 16, last)].m * weights.y
                   + joints[min(high & 0xffff, last)].m * weights.z
                   + joints[min(high >> 16, last)].m * weights.w;

    store(at + push.position, mul(blend, float4(load(at + push.position), 1.0)).xyz);
    store(at + push.normal, direction(blend, load(at + push.normal)));
    store(at + push.tangent, direction(blend, load(at + push.tangent)));
}

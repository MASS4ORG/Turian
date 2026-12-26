// Morphs and skins the vertices of a mesh into an ordinary vertex buffer. Vertices are read and written as raw words,
// because the tightly packed C# Vertex layout does not follow std430 struct rules.

struct Push {
    uint first;
    uint count;
    uint jointCount;
    uint stride;   // words per vertex
    uint position; // word offsets within a vertex
    uint normal;
    uint tangent;
    uint targetCount; // morph targets with a weight
    uint morphed;     // whether the mesh has morph targets
    uint morphStart;  // word of the deform buffer the morph deltas start at
};

static const uint skinStride = 6;  // four 16-bit joint indices in two words, then four weights
static const uint deltaStride = 9; // position, normal and tangent deltas

[[vk::binding(0, 0)]] StructuredBuffer<uint> source;
[[vk::binding(1, 0)]] StructuredBuffer<uint> deform; // skin influences, then morph deltas
[[vk::binding(2, 0)]] RWStructuredBuffer<uint> posed;
// The columns of every joint matrix, then (weight, first vertex, vertex count, first delta) of every active target.
[[vk::binding(3, 0)]] StructuredBuffer<uint4> inputs;
[[vk::push_constant]] Push push;

float3 load(uint at) {
    return float3(asfloat(source[at]), asfloat(source[at + 1]), asfloat(source[at + 2]));
}

float3 loadDelta(uint at) {
    return float3(asfloat(deform[at]), asfloat(deform[at + 1]), asfloat(deform[at + 2]));
}

void store(uint at, float3 value) {
    posed[at] = asuint(value.x);
    posed[at + 1] = asuint(value.y);
    posed[at + 2] = asuint(value.z);
}

float3 unit(float3 moved, float3 fallback) {
    float lengthSquared = dot(moved, moved);
    return lengthSquared > 0.0 ? moved * rsqrt(lengthSquared) : fallback;
}

float4 column(uint joint, uint index) {
    return asfloat(inputs[joint * 4 + index]);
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
    float4 weights = float4(0.0);
    if (push.jointCount > 0) {
        weights = float4(asfloat(deform[influence + 2]), asfloat(deform[influence + 3]),
                         asfloat(deform[influence + 4]), asfloat(deform[influence + 5]));
    }

    // A rigid vertex has no weights. Without morph targets the posed buffer already holds it.
    bool skinned = dot(weights, float4(1.0)) > 0.0;
    if (!skinned && push.morphed == 0) {
        return;
    }

    float3 position = load(at + push.position);
    float3 normal = load(at + push.normal);
    float3 tangent = load(at + push.tangent);
    for (uint t = 0; t < push.targetCount; t++) {
        uint4 target = inputs[push.jointCount * 4 + t];
        uint covered = vertex - target.y; // wraps around for vertices before the range
        if (covered < target.z) {
            float weight = asfloat(target.x);
            uint delta = push.morphStart + target.w + covered * deltaStride;
            position += weight * loadDelta(delta);
            normal += weight * loadDelta(delta + 3);
            tangent += weight * loadDelta(delta + 6);
        }
    }

    if (skinned) {
        uint low = deform[influence];
        uint high = deform[influence + 1];
        uint last = push.jointCount - 1;
        uint4 joint = min(uint4(low & 0xffff, low >> 16, high & 0xffff, high >> 16), uint4(last));
        float4 x = float4(0.0);
        float4 y = float4(0.0);
        float4 z = float4(0.0);
        float4 w = float4(0.0);
        for (uint k = 0; k < 4; k++) {
            x += column(joint[k], 0) * weights[k];
            y += column(joint[k], 1) * weights[k];
            z += column(joint[k], 2) * weights[k];
            w += column(joint[k], 3) * weights[k];
        }

        position = (x * position.x + y * position.y + z * position.z + w).xyz;
        normal = (x * normal.x + y * normal.y + z * normal.z).xyz;
        tangent = (x * tangent.x + y * tangent.y + z * tangent.z).xyz;
    }

    store(at + push.position, position);
    store(at + push.normal, unit(normal, load(at + push.normal)));
    store(at + push.tangent, unit(tangent, load(at + push.tangent)));
}

// Slang port of testMesh.task, testMesh.mesh and testMesh.frag. The task stage dispatches one mesh group per triangle
// count; each mesh group emits one triangle offset along z by its dispatch index.

struct GlobalUbo {
    column_major float4x4 projection;
    column_major float4x4 view;
};

struct MeshPush {
    column_major float4x4 modelMatrix;
};

struct SboMeshTest {
    uint triangleCount;
    float triangleSpacing;
    float triangleHeight;
    float triangleWidth;
};

[[vk::binding(0, 0)]] ConstantBuffer<GlobalUbo> ubo;
[[vk::binding(1, 0)]] StructuredBuffer<SboMeshTest> sbo;
[[vk::push_constant]] ConstantBuffer<MeshPush> push;

// DispatchMesh takes a payload; the mesh stage reads none.
struct TaskPayload {
    uint unused;
};

struct MeshVertex {
    float4 position : SV_Position;
    [[vk::location(0)]] float4 color;
};

struct FragmentInput {
    [[vk::location(0)]] float4 color;
};

static const float4 positions[3] = {
    float4( 0.0, -1.0, 0.0, 1.0),
    float4(-1.0,  1.0, 0.0, 1.0),
    float4( 1.0,  1.0, 0.0, 1.0)
};

static const float4 colors[3] = {
    float4(0.0, 1.0, 0.0, 1.0),
    float4(0.0, 0.0, 1.0, 1.0),
    float4(1.0, 0.0, 0.0, 1.0)
};

[shader("amplification")]
[numthreads(1, 1, 1)]
void tsMain() {
    TaskPayload payload;
    payload.unused = 0;
    DispatchMesh(sbo[0].triangleCount, 1, 1, payload);
}

[shader("mesh")]
[outputtopology("triangle")]
[numthreads(1, 1, 1)]
void msMain(
    uint3 dispatchId : SV_DispatchThreadID,
    uint groupIndex : SV_GroupIndex,
    out vertices MeshVertex verts[3],
    out indices uint3 tris[1])
{
    // TODO: Need to implement lighting and heigh/width
    SetMeshOutputCounts(3, 1);
    float4 offset = float4(0.0, 0.0, dispatchId.x * sbo[0].triangleSpacing, 0.0);
    float4x4 mvp = mul(ubo.projection, mul(ubo.view, push.modelMatrix));
    for (uint i = 0; i < 3; i++) {
        verts[i].position = mul(mvp, positions[i] + offset);
        verts[i].color = colors[i];
    }
    tris[groupIndex] = uint3(0, 1, 2);
}

[shader("fragment")]
float4 psMain(FragmentInput input) : SV_Target0 {
    return input.color;
}

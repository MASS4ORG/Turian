// Slang port of gizmoShader.vert and gizmoShader.frag. Each line segment is submitted as 6 vertices (two triangles);
// the vertex stage expands the quad in screen space (pixel thickness) and snaps depth to the projected segment.
// Matrices are column_major, as in standardShader.slang.

struct GizmoUbo {
    column_major float4x4 projection;
    column_major float4x4 view;
};

struct GizmoPush {
    float2 viewportSize; // framebuffer size in pixels
    float depthOffset;   // NDC depth bias applied to the final position
};

[[vk::binding(0, 0)]] ConstantBuffer<GizmoUbo> ubo;
[[vk::push_constant]] ConstantBuffer<GizmoPush> push;

struct VertexInput {
    [[vk::location(0)]] float3 aA;
    [[vk::location(1)]] float3 aB;
    [[vk::location(2)]] float4 aColor;
    [[vk::location(3)]] float aThickness;
    [[vk::location(4)]] float aSide; // +1 / -1 across the segment width
    [[vk::location(5)]] float aEnd;  // -1 anchored at A, +1 anchored at B
};

struct VertexOutput {
    [[vk::location(0)]] float4 fragColor;
    float4 position : SV_Position;
};

struct FragmentInput {
    [[vk::location(0)]] float4 fragColor;
};

float4 gizmoPosition(VertexInput input) {
    float4 offscreen = float4(0.0, 0.0, 2.0, 1.0);
    float4 p1 = mul(ubo.projection, mul(ubo.view, float4(input.aA, 1.0)));
    float4 p2 = mul(ubo.projection, mul(ubo.view, float4(input.aB, 1.0)));

    // Filled primitives use their world vertex directly instead of expanding a line.
    if (input.aThickness <= 0.0) {
        float4 filled = p1;
        filled.z += push.depthOffset * p1.w;
        return filled;
    }

    // Clip to the near plane before dividing by W so crossing segments cannot fold across the view.
    if (p1.z < 0.0 && p2.z < 0.0) return offscreen;
    if (p1.z < 0.0) p1 = lerp(p1, p2, -p1.z / (p2.z - p1.z));
    if (p2.z < 0.0) p2 = lerp(p2, p1, -p2.z / (p1.z - p2.z));

    // A vertex is at/behind the far plane in clip space when z >= w (NDC z in [0;1]). Skip segments entirely beyond it.
    if (p1.z >= p1.w && p2.z >= p2.w) return offscreen;

    // Skip segments fully behind the camera (w <= 0).
    if (p1.w <= 0.0 && p2.w <= 0.0) return offscreen;

    // Clamp the far end of a segment straddling the far plane so the quad does not blow up.
    if (p2.z > p2.w && p1.z < p1.w) {
        float t = (p1.w - p1.z) / ((p2.z - p1.z) - (p2.w - p1.w));
        p2 = lerp(p1, p2, clamp(t, 0.0, 1.0));
    }
    if (p1.z > p1.w && p2.z < p2.w) {
        float t = (p2.w - p2.z) / ((p1.z - p2.z) - (p1.w - p2.w));
        p1 = lerp(p2, p1, clamp(t, 0.0, 1.0));
    }

    // NDC [-1;1] -> framebuffer pixels (NVK viewport is never Y-flipped).
    float2 pxl1 = (p1.xy / p1.w + 1.0) * 0.5 * push.viewportSize;
    float2 pxl2 = (p2.xy / p2.w + 1.0) * 0.5 * push.viewportSize;

    float2 dir = pxl2 - pxl1;
    float len = length(dir);
    float2 tangent = len > 1e-4 ? dir / len : float2(1.0, 0.0);
    float2 normal = float2(-tangent.y, tangent.x);

    float halfThickness = input.aThickness * 0.5;
    float2 base = input.aEnd < 0.0 ? pxl1 : pxl2;
    float2 corner = base + normal * (input.aSide * halfThickness) + tangent * (input.aEnd * halfThickness);

    float2 cornerNdc = (corner / push.viewportSize) * 2.0 - 1.0;
    float cornerZ = (input.aEnd < 0.0 ? p1.z / p1.w : p2.z / p2.w) + push.depthOffset;
    float cornerW = input.aEnd < 0.0 ? p1.w : p2.w;
    return float4(cornerNdc * cornerW, cornerZ * cornerW, cornerW);
}

[shader("vertex")]
VertexOutput vsMain(VertexInput input) {
    VertexOutput output;
    output.fragColor = input.aColor;
    output.position = gizmoPosition(input);
    return output;
}

[shader("fragment")]
float4 psMain(FragmentInput input) : SV_Target0 {
    return input.fragColor;
}

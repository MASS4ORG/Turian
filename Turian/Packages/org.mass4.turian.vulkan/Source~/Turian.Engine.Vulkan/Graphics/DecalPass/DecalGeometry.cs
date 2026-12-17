namespace Turian.Engine.Core;

/// <summary>
/// The unit box a decal occupies, as 36 corners: twelve triangles, each counter-clockwise seen from outside. The decal pass
/// culls front faces, so only the far walls rasterize and each pixel blends once.
/// </summary>
static class DecalGeometry
{
    static readonly Vector3[] Corners = Build();

    /// <summary>The corner at vertex <paramref name="index"/> of the 36, each axis from -0.5 to 0.5.</summary>
    /// <param name="index">The vertex index, from 0 to 35.</param>
    public static Vector3 Corner(int index) => Corners[index];

    static Vector3[] Build()
    {
        var corners = new Vector3[36];
        var next = 0;
        for (var axis = 0; axis < 3; axis++)
        {
            for (var sign = -1f; sign <= 1f; sign += 2f)
            {
                // (u, v, axis) is right-handed, so the loop is counter-clockwise about +axis, and reversed on the -axis face.
                var u = (axis + 1) % 3;
                var v = (axis + 2) % 3;
                (float, float)[] loop = sign > 0f
                    ? [(-0.5f, -0.5f), (0.5f, -0.5f), (0.5f, 0.5f), (-0.5f, 0.5f)]
                    : [(-0.5f, -0.5f), (-0.5f, 0.5f), (0.5f, 0.5f), (0.5f, -0.5f)];
                var quad = loop.Select(point => Point(axis, sign * 0.5f, u, point.Item1, v, point.Item2)).ToArray();
                corners[next++] = quad[0];
                corners[next++] = quad[1];
                corners[next++] = quad[2];
                corners[next++] = quad[0];
                corners[next++] = quad[2];
                corners[next++] = quad[3];
            }
        }

        return corners;
    }

    static Vector3 Point(int axis, float axisValue, int u, float uValue, int v, float vValue)
    {
        var values = new float[3];
        values[axis] = axisValue;
        values[u] = uValue;
        values[v] = vValue;
        return new Vector3(values[0], values[1], values[2]);
    }
}

namespace Turian.Engine.Core;

public static partial class GltfModelReader
{
    sealed class MorphCollector
    {
        public List<MeshMorphs> Meshes { get; } = [];

        public List<float> Deltas { get; } = [];

        // Morphs are extra: a mesh with bad targets imports without them.
        public void Add(JsonElement root, JsonElement mesh, ReadOnlyMemory<byte>[] buffers, int vertexStart,
            int vertexCount, int subMeshStart, int subMeshCount)
        {
            var deltas = Deltas.Count;
            try
            {
                Read(root, mesh, buffers, vertexStart, vertexCount, subMeshStart, subMeshCount);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
                Deltas.RemoveRange(deltas, Deltas.Count - deltas);
                Log.Logger.LogWarning("Morph targets of mesh {Mesh} are not imported: {Reason}",
                    mesh.TryGetProperty("name", out var name) ? name.GetString() : "(unnamed)", ex.Message);
            }
        }

        // Gathers each target over every primitive of one mesh and keeps the range of vertices it moves.
        void Read(JsonElement root, JsonElement mesh, ReadOnlyMemory<byte>[] buffers, int vertexStart,
            int vertexCount, int subMeshStart, int subMeshCount)
        {
            var primitives = mesh.GetProperty("primitives");
            if (subMeshCount == 0 || !primitives[0].TryGetProperty("targets", out var first)
                || first.GetArrayLength() == 0)
            {
                return;
            }

            var targets = new MorphTarget[first.GetArrayLength()];
            var dense = new float[checked(vertexCount * MorphTarget.Stride)];
            for (var t = 0; t < targets.Length; t++)
            {
                Array.Clear(dense);
                var start = 0;
                foreach (var primitive in primitives.EnumerateArray())
                {
                    var count = GetAccessor(root,
                        primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32(), buffers).Count;
                    if (!primitive.TryGetProperty("targets", out var list) || list.GetArrayLength() != targets.Length)
                    {
                        throw new InvalidDataException("glTF primitives of one mesh must have the same morph targets.");
                    }

                    var values = dense.AsSpan(start * MorphTarget.Stride, count * MorphTarget.Stride);
                    ReadDeltas(root, list[t], "POSITION", buffers, count, values, 0);
                    ReadDeltas(root, list[t], "NORMAL", buffers, count, values, 3);
                    ReadDeltas(root, list[t], "TANGENT", buffers, count, values, 6);
                    start += count;
                }

                targets[t] = Store(dense, vertexStart);
            }

            Meshes.Add(new MeshMorphs((uint)subMeshStart, targets));
        }

        static void ReadDeltas(JsonElement root, JsonElement target, string name, ReadOnlyMemory<byte>[] buffers,
            int count, Span<float> values, int offset)
        {
            if (Attribute(root, target, name, 3, count, buffers) is not { } accessor)
            {
                return;
            }

            for (var i = 0; i < count; i++)
            {
                var value = accessor.Vector(i);
                var at = (i * MorphTarget.Stride) + offset;
                (values[at], values[at + 1], values[at + 2]) = (value.X, value.Y, value.Z);
            }
        }

        MorphTarget Store(float[] dense, int vertexStart)
        {
            var count = dense.Length / MorphTarget.Stride;
            var first = count;
            var last = -1;
            var radius = 0f;
            for (var i = 0; i < count; i++)
            {
                var delta = dense.AsSpan(i * MorphTarget.Stride, MorphTarget.Stride);
                if (!delta.ContainsAnyExcept(0f))
                {
                    continue;
                }

                first = Math.Min(first, i);
                last = i;
                radius = Math.Max(radius, new Vector3(delta[0], delta[1], delta[2]).Length());
            }

            var covered = Math.Max(0, last - first + 1);
            var deltaStart = (uint)Deltas.Count;
            if (covered > 0)
            {
                Deltas.AddRange(dense.AsSpan(first * MorphTarget.Stride, covered * MorphTarget.Stride));
            }

            return new MorphTarget((uint)(covered > 0 ? vertexStart + first : 0), (uint)covered, deltaStart, radius);
        }
    }
}

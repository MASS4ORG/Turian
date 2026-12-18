namespace Turian.Editor.Core;

public partial class GltfModelImporter
{
    /// <inheritdoc/>
    /// <remarks>Only the model's prefab child has content: the node tree of the default scene.</remarks>
    public string? CreateChildAssetContent(Guid parentAssetId, Asset child, string filePath)
    {
        if (child is not Prefab)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(ReadJson(filePath));
        return BuildHierarchy(parentAssetId, filePath, doc.RootElement) is { } hierarchy
            ? Serializer.Serialize(hierarchy.Root)
            : null;
    }

    static string ReadJson(string filePath) =>
        Path.GetExtension(filePath).Equals(".glb", StringComparison.OrdinalIgnoreCase)
            ? ModelUtils.LoadJsonFromGlb(filePath)
            : File.ReadAllText(filePath);

    static IEnumerable<Asset> HierarchyAssets(Guid parentAssetId, string filePath, JsonElement root)
    {
        if (BuildHierarchy(parentAssetId, filePath, root) is not { } hierarchy)
        {
            yield break;
        }

        foreach (var mesh in hierarchy.Meshes)
        {
            yield return mesh;
        }

        yield return new Prefab
        {
            Id = AssetIdFactory.Derive(parentAssetId, "prefab"),
            RelativePath = $"{Path.GetFileName(filePath)}#prefab",
        };
    }

    /// <summary>Walks the default scene like <see cref="GltfModelReader"/>, or returns null when the file has no scene graph.</summary>
    static Hierarchy? BuildHierarchy(Guid parentAssetId, string filePath, JsonElement root)
    {
        if (!root.TryGetProperty("meshes", out var meshes) || meshes.GetArrayLength() == 0
            || !root.TryGetProperty("scenes", out var scenes) || scenes.GetArrayLength() == 0
            || !root.TryGetProperty("nodes", out var nodes))
        {
            return null;
        }

        // Validates node and mesh indices and cycles, so the walk below cannot fail or recurse forever.
        GltfModelReader.GetMeshOrder(root);
        var scene = scenes[root.TryGetProperty("scene", out var index) ? index.GetInt32() : 0];
        if (!scene.TryGetProperty("nodes", out var roots) || roots.GetArrayLength() == 0)
        {
            return null;
        }

        var walker = new HierarchyWalker(parentAssetId, filePath, root, meshes, nodes);
        var rootName = Path.GetFileNameWithoutExtension(filePath);
        var sceneRoots = roots.EnumerateArray().Select(static value => value.GetInt32()).ToArray();
        if (sceneRoots.Length == 1)
        {
            var single = walker.Visit(sceneRoots[0]);
            single.Name = rootName;
            return new Hierarchy(walker.Meshes, single);
        }

        var container = walker.CreateNode(rootName, new Transform());
        foreach (var sceneRoot in sceneRoots)
        {
            walker.Visit(sceneRoot).Parent = container;
        }

        return new Hierarchy(walker.Meshes, container);
    }

    sealed record Hierarchy(List<MeshAsset> Meshes, Node Root);

    sealed class HierarchyWalker(Guid parentAssetId, string filePath, JsonElement root, JsonElement meshes,
        JsonElement nodes)
    {
        int nodeCounter;
        uint subMeshCursor;

        public List<MeshAsset> Meshes { get; } = [];

        public Node CreateNode(string name, Transform transform) => new()
        {
            Id = AssetIdFactory.Derive(parentAssetId, $"node:{nodeCounter++}"),
            Name = name,
            Transform = transform,
        };

        public Node Visit(int index)
        {
            var source = nodes[index];
            var name = source.TryGetProperty("name", out var value) ? value.GetString() : null;
            var node = CreateNode(string.IsNullOrEmpty(name) ? "Node" : name, LocalTransform(source));
            if (source.TryGetProperty("mesh", out var mesh) && AddMesh(mesh.GetInt32()) is { } asset)
            {
                node.AddComponent<ModelComponent>().Mesh = new AssetReference<MeshAsset>(asset.Id);
            }

            if (source.TryGetProperty("children", out var children))
            {
                foreach (var child in children.EnumerateArray())
                {
                    Visit(child.GetInt32()).Parent = node;
                }
            }

            return node;
        }

        MeshAsset? AddMesh(int meshIndex)
        {
            var count = 0u;
            var bounds = Bounds.Empty;
            foreach (var primitive in meshes[meshIndex].GetProperty("primitives").EnumerateArray())
            {
                var position = Accessor(primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32());
                var indices = primitive.TryGetProperty("indices", out var accessor) ? Accessor(accessor.GetInt32()) : position;
                // The reader builds no submesh for a primitive without indices.
                if (indices.GetProperty("count").GetInt32() == 0)
                {
                    continue;
                }

                count++;
                bounds = bounds.Encapsulate(PositionBounds(position));
            }

            if (count == 0)
            {
                return null;
            }

            var mesh = new MeshAsset
            {
                Id = AssetIdFactory.Derive(parentAssetId, $"mesh:{Meshes.Count}"),
                RelativePath = $"{Path.GetFileName(filePath)}#mesh:{Meshes.Count}",
                Model = new AssetReference<ModelAsset>(parentAssetId),
                SubMeshStart = subMeshCursor,
                SubMeshCount = count,
                Bounds = bounds,
            };
            subMeshCursor += count;
            Meshes.Add(mesh);
            return mesh;
        }

        JsonElement Accessor(int index) => root.GetProperty("accessors")[index];
    }

    static Bounds PositionBounds(JsonElement accessor) =>
        accessor.TryGetProperty("min", out var min) && accessor.TryGetProperty("max", out var max)
            ? new Bounds(Vector3Of(min), Vector3Of(max))
            : Bounds.Empty;

    static Vector3 Vector3Of(JsonElement array) =>
        new(array[0].GetSingle(), array[1].GetSingle(), array[2].GetSingle());

    static Transform LocalTransform(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var matrix) && matrix.GetArrayLength() == 16)
        {
            return FromMatrix(MemoryMarshal.Cast<float, Matrix4x4>(
                matrix.EnumerateArray().Select(static value => value.GetSingle()).ToArray())[0]);
        }

        return new Transform
        {
            Position = node.TryGetProperty("translation", out var translation) ? Vector3Of(translation) : Vector3.Zero,
            Orientation = node.TryGetProperty("rotation", out var rotation)
                ? new Quaternion(rotation[0].GetSingle(), rotation[1].GetSingle(), rotation[2].GetSingle(),
                    rotation[3].GetSingle())
                : Quaternion.Identity,
            Scale = node.TryGetProperty("scale", out var scale) ? Vector3Of(scale) : Vector3.One,
        };
    }

    static Transform FromMatrix(Matrix4x4 matrix) =>
        Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation)
            ? new Transform { Position = translation, Orientation = rotation, Scale = scale }
            : new Transform { Position = matrix.Translation };
}

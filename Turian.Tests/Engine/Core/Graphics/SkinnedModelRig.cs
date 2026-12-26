namespace Turian.Tests;

/// <summary>
/// A two-joint strip along X registered in an asset database: the left half follows <c>joint0</c>, the right half
/// follows its child <c>joint1</c>, both at the origin.
/// </summary>
sealed class SkinnedModelRig : IDisposable
{
    public const float HalfHeight = 0.15f;

    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("turian-skin-");
    readonly ServiceProvider services;

    public SkinnedModelRig()
    {
        var skeletonId = Register(new SkeletonAsset
        {
            Id = Guid.NewGuid(),
            Names = ["joint0", "joint1"],
            Parents = [-1, 0],
            Rest = [Transform.Identity, Transform.Identity],
        });
        SkinId = Register(new SkinAsset
        {
            Id = Guid.NewGuid(),
            Skeleton = new AssetReference<SkeletonAsset>(skeletonId),
            Joints = [0, 1],
            InverseBinds = [Matrix4x4.Identity, Matrix4x4.Identity],
            JointBounds =
            [
                new Bounds(new(-0.5f, -HalfHeight, 0f), new(0f, HalfHeight, 0f)),
                new Bounds(new(0f, -HalfHeight, 0f), new(0.5f, HalfHeight, 0f)),
            ],
        });
        services = new ServiceCollection().AddSingleton(Database).BuildServiceProvider();
    }

    public AssetDatabase Database { get; } = new();

    public Guid SkinId { get; }

    public static ModelBuilder Strip()
    {
        float[] columns = [-0.5f, 0f, 0f, 0.5f];
        ushort[] jointOfColumn = [0, 0, 1, 1];
        var vertices = new Vertex[columns.Length * 2];
        var skin = new SkinVertex[vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            vertices[i] = new Vertex(new Vector3(columns[i / 2], i % 2 == 0 ? -HalfHeight : HalfHeight, 0f),
                Vector3.One)
            { Normal = new Vector3(0f, 0f, -1f), Tangent = new Vector4(1f, 0f, 0f, 1f) };
            skin[i] = new SkinVertex(SkinVertex.Pack(jointOfColumn[i / 2], 0, 0, 0), Vector4.UnitX);
        }

        return new ModelBuilder
        {
            Vertices = vertices,
            SkinVertices = skin,
            Indices = [0, 2, 3, 0, 3, 1, 4, 6, 7, 4, 7, 5],
        };
    }

    /// <summary>Adds a posable copy of the strip under <paramref name="parent"/> and returns its component.</summary>
    public SkinnedModelComponent AddStrip(Node parent, Model? model, Vector3 position, float scale = 1f)
    {
        var holder = new Node { Name = "model", Position = position, Scale = new Vector3(scale), Parent = parent };
        var joint = new Node { Name = "joint0", Parent = holder };
        _ = new Node { Name = "joint1", Parent = joint };
        var mesh = new Node { Name = "mesh", Parent = holder };
        var component = new SkinnedModelComponent
        {
            ModelOverride = model,
            Skin = new AssetReference<SkinAsset>(SkinId),
            SkeletonRoot = holder,
        };
        mesh.AddComponent(component);
        holder.Awake(parent, services);
        return component;
    }

    public static Node Joint(SkinnedModelComponent component, int index)
    {
        var joint = component.SkeletonRoot!.Children[0];
        return index == 0 ? joint : joint.Children[0];
    }

    public Guid Register<T>(T asset)
        where T : Asset
    {
        asset.RelativePath = Path.Combine(directory.CreateSubdirectory("Assets").FullName, $"{asset.Id:N}.asset");
        var path = Path.Combine(directory.FullName, $"{asset.Id:N}.json");
        File.WriteAllText(path, Serializer.Serialize(asset));
        Assert.True(Database.RegisterAsset(asset, path));
        return asset.Id;
    }

    public void Dispose()
    {
        services.Dispose();
        directory.Delete(recursive: true);
    }
}

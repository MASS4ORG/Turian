namespace Turian.Tests;

/// <summary>
/// Writes a small ASCII FBX into a temporary directory: a node hierarchy with three quad meshes (one shared by two
/// nodes), two materials that each name a different external texture, and normals plus UVs on every mesh.
/// </summary>
public sealed class GeneratedFbxFixture : IDisposable
{
    /// <summary>The texture paths the two materials reference, relative to the FBX file.</summary>
    public static readonly string[] TextureFiles = ["Textures/grid_BaseColor.png", "Textures/stripe_BaseColor.png"];

    /// <summary>Initializes a new instance of the <see cref="GeneratedFbxFixture"/> class and writes its files.</summary>
    public GeneratedFbxFixture()
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("turian-fbx-fixture-").FullName;
        _ = System.IO.Directory.CreateDirectory(Path.Combine(Directory, "Textures"));
        FbxPath = Path.Combine(Directory, "scene.fbx");
        File.WriteAllText(FbxPath, BuildFbx());
        foreach (var texture in TextureFiles)
        {
            File.WriteAllBytes(Path.Combine(Directory, texture), BuildPng());
        }
    }

    /// <summary>Gets the temporary directory holding the fixture files.</summary>
    public string Directory { get; }

    /// <summary>Gets the absolute path of the generated FBX file.</summary>
    public string FbxPath { get; }

    /// <summary>Deletes the temporary directory.</summary>
    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

    static string BuildFbx()
    {
        // Geometries 1-3 are quads at different offsets; models: Root > [A(g1,m1), B(g2,m2) > [C(g3,m1)], D(g1,m2)].
        var text = new StringBuilder();
        _ = text.AppendLine("FBXHeaderExtension:  {\n\tFBXHeaderVersion: 1003\n\tFBXVersion: 7500\n}");
        _ = text.AppendLine("Objects:  {");
        for (var i = 0; i < 3; i++)
        {
            AppendGeometry(text, 100 + i, offset: i * 2);
        }

        AppendMaterial(text, 200, "matA", 1, 0, 0);
        AppendMaterial(text, 201, "matB", 0, 0, 1);
        for (var i = 0; i < TextureFiles.Length; i++)
        {
            AppendTexture(text, 300 + i, TextureFiles[i].Replace('/', '\\'));
        }

        AppendModel(text, 1, "Root", "Null", "0, 0, 0");
        AppendModel(text, 2, "NodeA", "Mesh", "1, 0, 0");
        AppendModel(text, 3, "NodeB", "Mesh", "0, 2, 0");
        AppendModel(text, 4, "NodeC", "Mesh", "0, 0, 3");
        AppendModel(text, 5, "NodeD", "Mesh", "-4, 0, 0");
        _ = text.AppendLine("}");
        _ = text.AppendLine("Connections:  {");
        string[] links =
        [
            "\"OO\", 1, 0", "\"OO\", 2, 1", "\"OO\", 3, 1", "\"OO\", 4, 3", "\"OO\", 5, 1",
            "\"OO\", 100, 2", "\"OO\", 101, 3", "\"OO\", 102, 4", "\"OO\", 100, 5",
            "\"OO\", 200, 2", "\"OO\", 201, 3", "\"OO\", 200, 4", "\"OO\", 201, 5",
            "\"OP\", 300, 200, \"DiffuseColor\"", "\"OP\", 301, 201, \"DiffuseColor\"",
        ];
        foreach (var link in links)
        {
            _ = text.AppendLine(CultureInfo.InvariantCulture, $"\tC: {link}");
        }

        _ = text.AppendLine("}");
        return text.ToString();
    }

    static void AppendGeometry(StringBuilder text, int id, int offset)
    {
        var vertices = string.Join(
            ",",
            new[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 }.Select((value, index) => index % 3 == 0 ? value + offset : value));
        var normals = string.Join(",", Enumerable.Repeat("0,0,1", 4));
        _ = text.AppendLine(CultureInfo.InvariantCulture, $$"""
            Geometry: {{id}}, "Geometry::g{{id}}", "Mesh" {
                Vertices: *12 { a: {{vertices}} }
                PolygonVertexIndex: *4 { a: 0,1,2,-4 }
                GeometryVersion: 124
                LayerElementNormal: 0 {
                    Version: 101
                    Name: ""
                    MappingInformationType: "ByPolygonVertex"
                    ReferenceInformationType: "Direct"
                    Normals: *12 { a: {{normals}} }
                }
                LayerElementUV: 0 {
                    Version: 101
                    Name: ""
                    MappingInformationType: "ByPolygonVertex"
                    ReferenceInformationType: "IndexToDirect"
                    UV: *8 { a: 0,0,1,0,1,1,0,1 }
                    UVIndex: *4 { a: 0,1,2,3 }
                }
                LayerElementMaterial: 0 {
                    Version: 101
                    Name: ""
                    MappingInformationType: "AllSame"
                    ReferenceInformationType: "IndexToDirect"
                    Materials: *1 { a: 0 }
                }
                Layer: 0 {
                    Version: 100
                    LayerElement:  { Type: "LayerElementNormal"
                        TypedIndex: 0 }
                    LayerElement:  { Type: "LayerElementMaterial"
                        TypedIndex: 0 }
                    LayerElement:  { Type: "LayerElementUV"
                        TypedIndex: 0 }
                }
            }
            """);
    }

    static void AppendMaterial(StringBuilder text, int id, string name, int red, int green, int blue) =>
        text.AppendLine(CultureInfo.InvariantCulture, $$"""
            Material: {{id}}, "Material::{{name}}", "" {
                Version: 102
                ShadingModel: "lambert"
                Properties70:  {
                    P: "DiffuseColor", "Color", "", "A", {{red}}, {{green}}, {{blue}}
                }
            }
            """);

    static void AppendTexture(StringBuilder text, int id, string file) =>
        text.AppendLine(CultureInfo.InvariantCulture, $$"""
            Texture: {{id}}, "Texture::t{{id}}", "" {
                Type: "TextureVideoClip"
                Version: 202
                FileName: "{{file}}"
                RelativeFilename: "{{file}}"
            }
            """);

    static void AppendModel(StringBuilder text, int id, string name, string kind, string translation) =>
        text.AppendLine(CultureInfo.InvariantCulture, $$"""
            Model: {{id}}, "Model::{{name}}", "{{kind}}" {
                Version: 232
                Properties70:  {
                    P: "Lcl Translation", "Lcl Translation", "", "A", {{translation}}
                }
            }
            """);

    static byte[] BuildPng()
    {
        using var raw = new MemoryStream();
        using (var deflate = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var row = 0; row < 4; row++)
            {
                deflate.WriteByte(0);
                deflate.Write(new byte[16]);
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, 4);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 4);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, raw.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        stream.Write(number);
        stream.Write(type);
        stream.Write(data);
        var crc = Crc32(Crc32(0xFFFFFFFFu, type), data) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        stream.Write(number);
    }

    static uint Crc32(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return crc;
    }
}

namespace Turian.Tests;

/// <summary>Reads the encoded bytes of images a glTF file embeds, from data URIs or buffer views.</summary>
public sealed class GltfEmbeddedImageTests : IDisposable
{
    static readonly byte[] Pixels = [0x89, 0x50, 0x4E, 0x47];

    readonly string root = Directory.CreateTempSubdirectory("turian-gltf-image-").FullName;

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(root, recursive: true);

    string Write(string json)
    {
        var path = Path.Combine(root, "model.gltf");
        File.WriteAllText(path, json);
        return path;
    }

    static string DataUri(byte[] bytes) => $"data:application/octet-stream;base64,{Convert.ToBase64String(bytes)}";

    /// <summary>An image given as a data URI is decoded directly.</summary>
    [Fact]
    public void DecodesADataUriImage()
    {
        var path = Write($$"""{ "images": [{ "uri": "{{DataUri(Pixels)}}" }] }""");

        Assert.Equal(Pixels, ModelUtils.LoadGltfEmbeddedImage(path, 0));
    }

    /// <summary>An image in a buffer view is cut from the buffer, which may itself be a data URI.</summary>
    [Fact]
    public void CutsBufferViewFromADataUriBuffer()
    {
        var bytes = new byte[] { 0, 0, 0xAA }.Concat(Pixels).ToArray();
        var path = Write($$"""
            {
              "buffers": [{ "uri": "{{DataUri(bytes)}}", "byteLength": 7 }],
              "bufferViews": [{ "buffer": 0, "byteOffset": 3, "byteLength": 4 }],
              "images": [{ "bufferView": 0 }]
            }
            """);

        Assert.Equal(Pixels, ModelUtils.LoadGltfEmbeddedImage(path, 0));
    }

    /// <summary>A buffer with no URI and no binary chunk, as in a plain glTF, reads as empty.</summary>
    [Fact]
    public void ReadsAnUnsourcedBufferAsEmpty()
    {
        var path = Write("""
            {
              "buffers": [{ "byteLength": 0 }],
              "bufferViews": [{ "buffer": 0, "byteLength": 0 }],
              "images": [{ "bufferView": 0 }]
            }
            """);

        Assert.Empty(ModelUtils.LoadGltfEmbeddedImage(path, 0)!);
    }

    /// <summary>A buffer stored as a file beside the glTF is read from that file.</summary>
    [Fact]
    public void CutsBufferViewFromAFileBuffer()
    {
        File.WriteAllBytes(Path.Combine(root, "pixels.bin"), Pixels);
        var path = Write("""
            {
              "buffers": [{ "uri": "pixels.bin", "byteLength": 4 }],
              "bufferViews": [{ "buffer": 0, "byteLength": 4 }],
              "images": [{ "bufferView": 0 }]
            }
            """);

        Assert.Equal(Pixels, ModelUtils.LoadGltfEmbeddedImage(path, 0));
    }

    /// <summary>External image files, missing indices and files without images give no bytes.</summary>
    [Theory]
    [InlineData("""{ "images": [{ "uri": "external.png" }] }""", 0)]
    [InlineData("""{ "images": [{ "uri": "external.png" }] }""", 1)]
    [InlineData("""{ "images": [{ "uri": "external.png" }] }""", -1)]
    [InlineData("""{ "meshes": [] }""", 0)]
    [InlineData("""{ "images": [{ "name": "orphan" }], "bufferViews": [] }""", 0)]
    public void ReturnsNullWhenNothingIsEmbedded(string json, int index)
    {
        Assert.Null(ModelUtils.LoadGltfEmbeddedImage(Write(json), index));
    }

    /// <summary>The GLB container is read for its JSON chunk and its binary chunk.</summary>
    [Fact]
    public void ReadsBufferViewFromAGlbBinaryChunk()
    {
        var json = Encoding.UTF8.GetBytes(
            """{"buffers":[{"byteLength":4}],"bufferViews":[{"buffer":0,"byteLength":4}],"images":[{"bufferView":0}]}""");
        var glb = BuildGlb(json, Pixels);
        var path = Path.Combine(root, "model.glb");
        File.WriteAllBytes(path, glb);

        Assert.Equal(Pixels, ModelUtils.LoadGltfEmbeddedImage(path, 0));
    }

    static byte[] BuildGlb(byte[] json, byte[] binary)
    {
        var jsonPadded = json.Concat(Enumerable.Repeat((byte)0x20, (4 - json.Length % 4) % 4)).ToArray();
        var binaryPadded = binary.Concat(new byte[(4 - binary.Length % 4) % 4]).ToArray();
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write((uint)(12 + 8 + jsonPadded.Length + 8 + binaryPadded.Length));
            writer.Write((uint)jsonPadded.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(jsonPadded);
            writer.Write((uint)binaryPadded.Length);
            writer.Write(0x004E4942u);
            writer.Write(binaryPadded);
        }

        return stream.ToArray();
    }
}

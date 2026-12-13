namespace Turian.Tests;

/// <summary>Tests for the alpha mode a base color texture implies from its alpha channel.</summary>
public class TextureAlphaScanTests
{
    // Mip 0 starts after the 128-byte DDS header written by DdsFixture.
    const int headerLength = 128;

    /// <summary>A DXT5 block whose alpha palette is 255, 0 and index 0 for every pixel: fully on.</summary>
    [Fact]
    public void Dxt5_AllOpaque_IsOpaque()
    {
        var file = DxtBlock("DXT5", 16, [255, 255, 0, 0, 0, 0, 0, 0]);

        Assert.Equal(AlphaMode.Opaque, TextureAlphaScan.Infer(file));
    }

    /// <summary>Palette 255 and 0 with pixels on both ends: cutout alpha.</summary>
    [Fact]
    public void Dxt5_OnAndOffOnly_IsMask()
    {
        var file = DxtBlock("DXT5", 16, [255, 0, 0x08, 0, 0, 0, 0, 0]);

        Assert.Equal(AlphaMode.Mask, TextureAlphaScan.Infer(file));
    }

    /// <summary>Palette index 2 of 255 and 0 is 218, a partial value: translucent alpha.</summary>
    [Fact]
    public void Dxt5_PartialAlpha_IsBlend()
    {
        var file = DxtBlock("DXT5", 16, [255, 0, 0x02, 0, 0, 0, 0, 0]);

        Assert.Equal(AlphaMode.Blend, TextureAlphaScan.Infer(file));
    }

    /// <summary>A BC1 block with color0 above color1 has no transparent index.</summary>
    [Fact]
    public void Dxt1_FourColorBlocks_AreOpaque()
    {
        var file = DxtBlock("DXT1", 8, [0xFF, 0xFF, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF]);

        Assert.Equal(AlphaMode.Opaque, TextureAlphaScan.Infer(file));
    }

    /// <summary>A BC1 block with color0 at or below color1 makes index 3 transparent: cutout alpha.</summary>
    [Fact]
    public void Dxt1_PunchThroughBlocks_AreMask()
    {
        var file = DxtBlock("DXT1", 8, [0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x00, 0x00]);

        Assert.Equal(AlphaMode.Mask, TextureAlphaScan.Infer(file));
    }

    /// <summary>Uncompressed pixels: alpha 0 and 255 make a mask, a 128 makes a blend, all 255 is opaque.</summary>
    [Theory]
    [InlineData(255, 255, AlphaMode.Opaque)]
    [InlineData(0, 255, AlphaMode.Mask)]
    [InlineData(128, 255, AlphaMode.Blend)]
    public void Tga_AlphaChannel_InfersMode(byte first, byte second, AlphaMode expected)
    {
        var file = Tga(2, 1,
            [0, 0, 0, first, 255, 255, 255, second]);

        Assert.Equal(expected, TextureAlphaScan.Infer(file));
    }

    /// <summary>A block-compressed file is cut short: the scan refuses it rather than reading past the end.</summary>
    [Fact]
    public void Dxt5_TruncatedMip_Throws()
    {
        var file = DdsFixture.Build("DXT5", 8, 8, mipMapCount: 1, blockBytes: 16);

        Assert.Throws<InvalidDataException>(() => TextureAlphaScan.Infer(file[..(headerLength + 16)]));
    }

    /// <summary>Builds a 4×4 DDS whose first block is <paramref name="block"/>, and reads its alpha.</summary>
    static byte[] DxtBlock(string fourCc, int blockBytes, byte[] block)
    {
        var file = DdsFixture.Build(fourCc, 4, 4, mipMapCount: 1, blockBytes: (uint)blockBytes);
        block.CopyTo(file, headerLength);
        return file;
    }

    /// <summary>An uncompressed 32-bit TGA with the given BGRA pixels.</summary>
    static byte[] Tga(ushort width, ushort height, byte[] bgra)
    {
        byte[] header =
        [
            0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 32, 8,
        ];
        return [.. header, .. bgra];
    }
}

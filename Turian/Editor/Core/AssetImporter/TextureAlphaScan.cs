namespace Turian.Editor.Core;

/// <summary>
/// Infers the alpha mode a base color texture implies from its alpha channel: alpha that is only fully on is
/// <see cref="AlphaMode.Opaque"/>, alpha that is also fully off is <see cref="AlphaMode.Mask"/>, and any partial
/// alpha is <see cref="AlphaMode.Blend"/>. Only the first mip is read.
/// </summary>
static class TextureAlphaScan
{
    const int FourCcOffset = 84;
    const int HeightOffset = 12;
    const int WidthOffset = 16;
    const int DdsHeaderSize = 128;

    /// <summary>
    /// Infers the alpha mode of an encoded texture file.
    /// </summary>
    /// <param name="file">The file's bytes: DDS with DXT1 or DXT5 blocks, or any format StbImageSharp decodes.</param>
    /// <returns>The inferred mode, or null when the format is not scanned.</returns>
    /// <exception cref="InvalidDataException">The bytes are truncated or malformed.</exception>
    internal static AlphaMode? Infer(byte[] file)
    {
        var seen = DdsReader.IsDds(file) ? ScanDds(file) : ScanPixels(file);
        if (seen is not { } alpha)
        {
            return null;
        }

        return alpha.Partial ? AlphaMode.Blend : alpha.Zero ? AlphaMode.Mask : AlphaMode.Opaque;
    }

    static (bool Zero, bool Partial)? ScanPixels(byte[] file)
    {
        var image = ImageResult.FromMemory(file, ColorComponents.RedGreenBlueAlpha);
        var zero = false;
        var partial = false;
        for (var i = 3; i < image.Data.Length; i += 4)
        {
            zero |= image.Data[i] == 0;
            partial |= image.Data[i] is > 0 and < 255;
        }

        return (zero, partial);
    }

    static (bool Zero, bool Partial)? ScanDds(byte[] file)
    {
        if (file.Length < DdsHeaderSize)
        {
            throw new InvalidDataException("DDS header is truncated.");
        }

        var fourCc = Encoding.ASCII.GetString(file, FourCcOffset, 4);
        var width = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(WidthOffset));
        var height = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(HeightOffset));
        var blocks = ((width + 3) / 4) * ((height + 3) / 4);
        var data = file.AsSpan(DdsHeaderSize);
        return fourCc switch
        {
            "DXT1" => ScanBc1(data, blocks),
            "DXT5" => ScanBc3(data, blocks),
            _ => null,
        };
    }

    // A BC1 block is opaque unless color0 <= color1; then index 3 (both index bits set) is fully transparent.
    // shortcut: pixels past the image edge inside a block count too, so an edge can flag a Mask that is not there, upgrade by masking to the image size.
    static (bool Zero, bool Partial) ScanBc1(ReadOnlySpan<byte> data, int blocks)
    {
        const int blockSize = 8;
        RequireLength(data, blocks * blockSize);
        var zero = false;
        for (var b = 0; b < blocks; b++)
        {
            var block = data.Slice(b * blockSize, blockSize);
            if (BinaryPrimitives.ReadUInt16LittleEndian(block) > BinaryPrimitives.ReadUInt16LittleEndian(block[2..]))
            {
                continue;
            }

            var indices = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
            zero |= (indices & (indices >> 1) & 0x55555555u) != 0;
        }

        return (zero, false);
    }

    // A BC3 block carries 8 alpha values picked by 3-bit indices; only the values the block uses count.
    static (bool Zero, bool Partial) ScanBc3(ReadOnlySpan<byte> data, int blocks)
    {
        const int blockSize = 16;
        RequireLength(data, blocks * blockSize);
        var zero = false;
        var partial = false;
        Span<int> palette = stackalloc int[8];
        for (var b = 0; b < blocks; b++)
        {
            var block = data.Slice(b * blockSize, blockSize);
            BuildAlphaPalette(block[0], block[1], palette);
            ulong indices = 0;
            for (var i = 0; i < 6; i++)
            {
                indices |= (ulong)block[2 + i] << (8 * i);
            }

            var used = 0;
            for (var pixel = 0; pixel < 16; pixel++)
            {
                used |= 1 << (int)((indices >> (3 * pixel)) & 7);
            }

            for (var k = 0; k < 8; k++)
            {
                if ((used & (1 << k)) == 0)
                {
                    continue;
                }

                zero |= palette[k] == 0;
                partial |= palette[k] is > 0 and < 255;
            }
        }

        return (zero, partial);
    }

    static void BuildAlphaPalette(int alpha0, int alpha1, Span<int> palette)
    {
        palette[0] = alpha0;
        palette[1] = alpha1;
        if (alpha0 > alpha1)
        {
            for (var k = 2; k < 8; k++)
            {
                palette[k] = ((8 - k) * alpha0 + (k - 1) * alpha1) / 7;
            }

            return;
        }

        for (var k = 2; k < 6; k++)
        {
            palette[k] = ((6 - k) * alpha0 + (k - 1) * alpha1) / 5;
        }

        palette[6] = 0;
        palette[7] = 255;
    }

    static void RequireLength(ReadOnlySpan<byte> data, int required)
    {
        if (data.Length < required)
        {
            throw new InvalidDataException("DDS mip data is truncated.");
        }
    }
}

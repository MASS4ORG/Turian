namespace Turian.Tests;

/// <summary>Verifies file extensions map to the texture and sound formats the importer understands.</summary>
public class AssetFormatExtensionsTests
{
    /// <summary>Texture paths map to the matching format, ignoring extension case.</summary>
    [Theory]
    [InlineData("a.png", TextureAssetFormat.Png)]
    [InlineData("a.JPG", TextureAssetFormat.Jpeg)]
    [InlineData("a.jpeg", TextureAssetFormat.Jpeg)]
    [InlineData("a.tga", TextureAssetFormat.Tga)]
    [InlineData("a.bmp", TextureAssetFormat.Bmp)]
    [InlineData("a.gif", TextureAssetFormat.Gif)]
    [InlineData("a.webp", TextureAssetFormat.Webp)]
    [InlineData("a.DDS", TextureAssetFormat.Dds)]
    [InlineData("a.txt", TextureAssetFormat.Unknown)]
    [InlineData("noextension", TextureAssetFormat.Unknown)]
    public void TextureFormat_FromFileExtension(string path, TextureAssetFormat expected) =>
        Assert.Equal(expected, TextureAssetFormatExtensions.FromFilePath(path));

    /// <summary>Audio paths map to the matching format, ignoring extension case.</summary>
    [Theory]
    [InlineData("a.wav", SoundAssetFormat.Wav)]
    [InlineData("a.MP3", SoundAssetFormat.Mp3)]
    [InlineData("a.ogg", SoundAssetFormat.Ogg)]
    [InlineData("a.flac", SoundAssetFormat.Flac)]
    [InlineData("a.aac", SoundAssetFormat.Aac)]
    [InlineData("a.txt", SoundAssetFormat.Unknown)]
    [InlineData("noextension", SoundAssetFormat.Unknown)]
    public void SoundFormat_FromFileExtension(string path, SoundAssetFormat expected) =>
        Assert.Equal(expected, SoundAssetFormatExtensions.FromFilePath(path));
}

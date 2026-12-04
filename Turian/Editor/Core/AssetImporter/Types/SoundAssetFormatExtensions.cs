namespace Turian.Editor.Core;

static class SoundAssetFormatExtensions
{
    static readonly Dictionary<string, SoundAssetFormat> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".wav"] = SoundAssetFormat.Wav,
        [".mp3"] = SoundAssetFormat.Mp3,
        [".ogg"] = SoundAssetFormat.Ogg,
        [".flac"] = SoundAssetFormat.Flac,
        [".aac"] = SoundAssetFormat.Aac
    };

    public static SoundAssetFormat FromFilePath(string filePath) =>
        Formats.GetValueOrDefault(Path.GetExtension(filePath), SoundAssetFormat.Unknown);
}

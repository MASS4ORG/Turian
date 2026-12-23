namespace Gaya.TextEditor.Tests;

public sealed class TextFileTests
{
    static readonly UTF32Encoding Utf32Be = new(bigEndian: true, byteOrderMark: true);

    public static TheoryData<string> Variants =>
        ["utf8", "utf8-bom", "utf16-le-bom", "utf16-be-bom", "utf32-le-bom", "utf32-be-bom"];

    public static byte[] Bytes(string variant, string text) => variant switch
    {
        "utf8" => new UTF8Encoding(false).GetBytes(text),
        "utf8-bom" => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)],
        "utf16-le-bom" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)],
        "utf16-be-bom" => [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(text)],
        "utf32-le-bom" => [.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes(text)],
        "utf32-be-bom" => [.. Utf32Be.GetPreamble(), .. Utf32Be.GetBytes(text)],
        _ => throw new ArgumentOutOfRangeException(nameof(variant)),
    };

    [Theory]
    [MemberData(nameof(Variants))]
    public void DecodesByTheMarkAndEncodesBackToTheSameBytes(string variant)
    {
        var original = Bytes(variant, "héllo €\r\nsecond");

        var content = TextFile.Decode(original);

        Assert.Equal("héllo €\r\nsecond", content.Text);
        Assert.Equal(variant != "utf8", content.HasBom);
        Assert.Null(content.ReadOnlyReason);
        Assert.Equal(original, TextFile.Encode(content.Text, content.Encoding, content.HasBom));
    }

    [Fact]
    public void ReadsAFileWithInvalidUtf8AsLatin1AndMarksItReadOnly()
    {
        var content = TextFile.Decode([0x61, 0xE9, 0x62]);

        Assert.Equal("aéb", content.Text);
        Assert.Equal(Encoding.Latin1, content.Encoding);
        Assert.False(content.HasBom);
        Assert.Contains("not valid UTF-8", content.ReadOnlyReason);
    }

    [Fact]
    public void ReadsAnEmptyFileAsEmptyUtf8Text()
    {
        var content = TextFile.Decode([]);

        Assert.Equal(string.Empty, content.Text);
        Assert.False(content.HasBom);
        Assert.Null(content.ReadOnlyReason);
    }

    [Fact]
    public void RefusesToEncodeWhatTheEncodingCannotHold()
    {
        var content = TextFile.Decode([]);

        Assert.Throws<EncoderFallbackException>(() => TextFile.Encode("\uD800", content.Encoding, hasBom: false));
    }
}

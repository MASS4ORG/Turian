namespace Gaya.TextEditor;

/// <summary>A decoded file: its text and what is needed to write it back the way it was read.</summary>
/// <param name="Text">The decoded text, without any byte order mark.</param>
/// <param name="Encoding">The encoding the file was read with and is written with.</param>
/// <param name="HasBom">Whether the file started with a byte order mark.</param>
/// <param name="ReadOnlyReason">Why the file may not be written, or null when it may.</param>
sealed record TextFileContent(string Text, Encoding Encoding, bool HasBom, string? ReadOnlyReason);

/// <summary>Reads and writes text files, keeping their encoding and byte order mark.</summary>
static class TextFile
{
    const string NotUtf8 = "The file is not valid UTF-8, so it is shown as Latin-1 and cannot be saved.";

    // The longest marks come first, because the UTF-16 little endian mark starts the UTF-32 one.
    static readonly Encoding[] Marked =
    [
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
    ];

    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Decodes a file by its byte order mark, or as UTF-8, or as Latin-1 when that is not valid.</summary>
    /// <param name="bytes">The file's content.</param>
    /// <returns>The text and how to write it back; a Latin-1 fallback is read-only.</returns>
    public static TextFileContent Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        foreach (var encoding in Marked)
        {
            if (bytes.AsSpan().StartsWith(encoding.Preamble))
            {
                return Read(bytes, encoding, hasBom: true);
            }
        }

        return Read(bytes, Utf8, hasBom: false);
    }

    /// <summary>Encodes text the way <see cref="Decode"/> read it.</summary>
    /// <param name="text">The text, with the line breaks it is saved with.</param>
    /// <param name="encoding">The encoding of the decoded file.</param>
    /// <param name="hasBom">Whether to start with the encoding's byte order mark.</param>
    /// <returns>The bytes to write.</returns>
    /// <exception cref="EncoderFallbackException">The text holds characters the encoding cannot write.</exception>
    public static byte[] Encode(string text, Encoding encoding, bool hasBom)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(encoding);
        var body = encoding.GetBytes(text);
        if (!hasBom)
        {
            return body;
        }

        var mark = encoding.Preamble;
        var bytes = new byte[mark.Length + body.Length];
        mark.CopyTo(bytes);
        body.CopyTo(bytes, mark.Length);
        return bytes;
    }

    static TextFileContent Read(byte[] bytes, Encoding encoding, bool hasBom)
    {
        var skip = hasBom ? encoding.Preamble.Length : 0;
        try
        {
            return new TextFileContent(encoding.GetString(bytes, skip, bytes.Length - skip), encoding, hasBom, null);
        }
        catch (DecoderFallbackException)
        {
            return new TextFileContent(Encoding.Latin1.GetString(bytes), Encoding.Latin1, HasBom: false, NotUtf8);
        }
    }
}

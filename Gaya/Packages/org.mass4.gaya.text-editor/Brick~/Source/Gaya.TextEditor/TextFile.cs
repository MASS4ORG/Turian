using System.Buffers;

namespace Gaya.TextEditor;

/// <summary>A decoded file: its text and what is needed to write it back the way it was read.</summary>
/// <param name="Text">The decoded text, without any byte order mark.</param>
/// <param name="Encoding">The encoding the file was read with and is written with.</param>
/// <param name="HasBom">Whether the file started with a byte order mark.</param>
/// <param name="ReadOnlyReason">Why the file may not be written, or null when it may.</param>
sealed record TextFileContent(string Text, Encoding Encoding, bool HasBom, string? ReadOnlyReason);

/// <summary>An encoding a file can be written with.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Encoding">The encoding.</param>
/// <param name="HasBom">Whether the file starts with its byte order mark.</param>
sealed record TextFileFormat(string Name, Encoding Encoding, bool HasBom);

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

    const int Probe = 8_000;

    // The C0 control characters that no text file uses: all but backspace, tab, the line breaks, form feed and escape.
    static readonly SearchValues<char> Binary = SearchValues.Create([.. Enumerable.Range(0, 32)
        .Select(static code => (char)code).Except(['\b', '\t', '\n', '\v', '\f', '\r', '\e'])]);

    /// <summary>The encodings the user can choose.</summary>
    public static IReadOnlyList<TextFileFormat> Formats { get; } =
    [
        new("UTF-8", Utf8, HasBom: false),
        new("UTF-8 BOM", Marked[2], HasBom: true),
        new("UTF-16 LE", Marked[4], HasBom: true),
        new("UTF-16 BE", Marked[3], HasBom: true),
    ];

    /// <summary>What the encoding of a decoded file is called.</summary>
    public static string NameOf(Encoding encoding, bool hasBom) =>
        Formats.FirstOrDefault(format => format.HasBom == hasBom && format.Encoding.Equals(encoding))?.Name
        ?? (encoding.Equals(Encoding.Latin1) ? "Latin-1" : encoding.WebName.ToUpperInvariant());

    /// <summary>Whether a file holds text, judged by its first bytes.</summary>
    /// <param name="path">The file's path; a file that does not exist is judged by its name.</param>
    /// <returns>False for a folder, an unreadable file and binary content.</returns>
    public static bool IsText(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return !Directory.Exists(path) && FileLanguages.IdOf(path) is not null;
            }

            // An empty file needs no read, and a pipe, which would block when opened, has no length either.
            if (file.Length == 0)
            {
                return true;
            }

            using var stream = File.OpenRead(path);
            var bytes = new byte[Probe];
            var count = stream.ReadAtLeast(bytes, Probe, throwOnEndOfStream: false);
            return !IsBinary(DecodeProbe(bytes.AsSpan(0, count)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether the start of a decoded file holds a character that text files do not use.</summary>
    public static bool IsBinary(ReadOnlySpan<char> text) =>
        text[..Math.Min(text.Length, Probe)].ContainsAny(Binary);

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

    // Only the control characters matter, which every encoding without a mark leaves as single bytes.
    static ReadOnlySpan<char> DecodeProbe(ReadOnlySpan<byte> bytes)
    {
        foreach (var encoding in Marked)
        {
            if (bytes.StartsWith(encoding.Preamble))
            {
                // Not flushed, so a character cut at the end of the probe is left out instead of being an error.
                var decoder = encoding.GetDecoder();
                decoder.Fallback = DecoderFallback.ReplacementFallback;
                var body = bytes[encoding.Preamble.Length..];
                var chars = new char[body.Length];
                return chars.AsSpan(0, decoder.GetChars(body, chars, flush: false));
            }
        }

        return Encoding.Latin1.GetString(bytes);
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

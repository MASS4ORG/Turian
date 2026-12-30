namespace Turian.Editor.Core;

/// <summary>
/// What Studio last read or wrote of a file it edits, which is how a write by anything else is told apart. A write that
/// leaves the text as it was does not count.
/// </summary>
/// <param name="path">Absolute path of the file.</param>
/// <param name="text">The content Studio knows.</param>
sealed class TrackedFile(string path, string? text = null)
{
    (DateTime, long) seen = StampOf(path);
    string? known = text;

    /// <summary>Where the file is now.</summary>
    public string Path { get; private set; } = path;

    /// <summary>Follows the file to where Studio or something else moved it.</summary>
    public void MoveTo(string to)
    {
        Path = to;
        seen = default;
    }

    /// <summary>Takes <paramref name="content"/> as what the file holds, after reading or writing it.</summary>
    public void Remember(string content)
    {
        known = content;
        Seen();
    }

    /// <summary>Whether <paramref name="content"/> is what Studio knows.</summary>
    public bool Holds(string content) => string.Equals(content, known, StringComparison.Ordinal);

    /// <summary>Stops reporting the file's current version, without accepting its content.</summary>
    public void Seen() => seen = StampOf(Path);

    /// <summary>The text of a file written since it was last seen; null when it was not, is gone or is locked.</summary>
    public string? ReadIfWritten()
    {
        var now = StampOf(Path);
        if (now == default || now == seen)
        {
            return null;
        }

        try
        {
            return File.ReadAllText(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static (DateTime, long) StampOf(string path) =>
        new FileInfo(path) is { Exists: true } file ? (file.LastWriteTimeUtc, file.Length) : default;
}

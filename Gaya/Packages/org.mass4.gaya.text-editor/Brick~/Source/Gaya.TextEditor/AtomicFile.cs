namespace Gaya.TextEditor;

/// <summary>Writes files so that a failed write never leaves half of the new content behind: the bytes go to a
/// temporary file beside the target first, which then replaces the target in one step.</summary>
static class AtomicFile
{
    /// <summary>Writes the bytes to a file, replacing it when it exists.</summary>
    public static void Write(string path, byte[] bytes) => Commit(Stage(path, bytes), path, overwrite: true);

    /// <summary>Writes the bytes to a temporary file beside the target and returns its path; nothing changes at the
    /// target until <see cref="Commit"/>.</summary>
    public static string Stage(string path, byte[] bytes)
    {
        var folder = Path.GetDirectoryName(path) ?? string.Empty;
        var temporary = Path.Combine(folder, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, bytes);
        }
        catch
        {
            Discard(temporary);
            throw;
        }

        return temporary;
    }

    /// <summary>Moves a staged file onto its target; a failed move removes the staged file.</summary>
    public static void Commit(string staged, string path, bool overwrite)
    {
        try
        {
            File.Move(staged, path, overwrite);
        }
        catch
        {
            Discard(staged);
            throw;
        }
    }

    /// <summary>Removes a staged file that will not be used; a file already gone is fine.</summary>
    public static void Discard(string staged)
    {
        try
        {
            File.Delete(staged);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A temporary file that cannot be removed is harmless; the edit's outcome does not depend on it.
        }
    }
}

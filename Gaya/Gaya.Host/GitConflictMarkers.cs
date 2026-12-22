namespace Gaya.Host;

/// <summary>Finds the markers git leaves in a file it could not merge.</summary>
public static class GitConflictMarkers
{
    /// <summary>
    /// Whether the file still holds both an opening and a closing conflict marker line. A file that cannot be read
    /// counts as free of markers, so a deleted conflict side can still be marked resolved.
    /// </summary>
    /// <param name="path">The file's absolute path.</param>
    /// <returns>True when the markers are still there.</returns>
    public static bool IsPresent(string path)
    {
        try
        {
            var opening = false;
            foreach (var line in File.ReadLines(path))
            {
                opening |= line.StartsWith("<<<<<<< ", StringComparison.Ordinal);
                if (opening && line.StartsWith(">>>>>>> ", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }
}

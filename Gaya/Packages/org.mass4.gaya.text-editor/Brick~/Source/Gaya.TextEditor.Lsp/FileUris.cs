namespace Gaya.TextEditor.Lsp;

/// <summary>Small conversions between the host's values and the protocol's.</summary>
static class FileUris
{
    /// <summary>The <c>file:</c> URI of an absolute path.</summary>
    public static string FromPath(string path) => new Uri(path).AbsoluteUri;

    /// <summary>The local path of a <c>file:</c> URI, whatever the platform and however the server escaped it (such
    /// as a Windows drive colon written <c>%3A</c>); null for any other kind of URI.</summary>
    public static string? ToPath(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile)
        {
            return null;
        }

        var path = parsed.LocalPath;
        return OperatingSystem.IsWindows() && IsDriveBehindSlash(path) ? path[1..].Replace('/', '\\') : path;
    }

    /// <summary>A JSON node as a standalone element that outlives it.</summary>
    public static JsonElement ToElement(JsonNode node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }

    // An escaped colon hides the drive from the Uri class, which then leaves a slash before it.
    static bool IsDriveBehindSlash(string path) =>
        path.Length >= 3 && (path[0] is '/' or '\\') && char.IsAsciiLetter(path[1]) && path[2] == ':';
}

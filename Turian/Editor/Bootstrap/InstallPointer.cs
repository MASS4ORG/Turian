using System.Text.RegularExpressions;

namespace Turian.Editor.Bootstrap;

/// <summary>Resolves the version selected by a packaged installation.</summary>
static partial class InstallPointer
{
    internal static string Read(string directory)
    {
        using var stream = new FileStream(Path.Combine(directory, "current"), FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var version = reader.ReadToEnd().TrimEnd('\r', '\n');
        if (!VersionPattern().IsMatch(version))
        {
            throw new InvalidDataException("The current pointer must contain a three-part version.");
        }

        return version;
    }

    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z")]
    private static partial Regex VersionPattern();
}

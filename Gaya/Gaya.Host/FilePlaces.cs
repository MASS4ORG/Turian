using System.Text.RegularExpressions;

namespace Gaya.Host;

/// <summary>
/// The places the file dialog lists on Linux. Asking a mount whether it is ready can block forever when it is a stuck
/// FUSE service, and the dialog shows nothing until it has its places, so drives come from the mount table alone.
/// </summary>
public static partial class FilePlaces
{
    const string MountTable = "/proc/mounts";

    /// <summary>The places for this system, or null to keep the dialog's own defaults.</summary>
    /// <param name="localization">Translates the place names; null keeps English.</param>
    /// <returns>The places to offer.</returns>
    public static IReadOnlyList<FilePlace>? ForThisSystem(IShellLocalization? localization = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var drives = File.Exists(MountTable) ? File.ReadLines(MountTable) : [];
        return Compose(localization, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), drives);
    }

    /// <summary>The folders that exist, then the drives of a mount table.</summary>
    /// <param name="localization">Translates the place names; null keeps English.</param>
    /// <param name="home">The user's folder.</param>
    /// <param name="desktop">The desktop folder, or empty.</param>
    /// <param name="documents">The documents folder, or empty.</param>
    /// <param name="mountTable">The lines of the mount table.</param>
    /// <returns>The places to offer.</returns>
    public static IReadOnlyList<FilePlace> Compose(IShellLocalization? localization, string home, string desktop,
        string documents, IEnumerable<string> mountTable)
    {
        string T(string source) => localization?.T(source) ?? source;

        FilePlace[] folders =
        [
            new(T(L("Home")), home, WidgetIcons.House),
            new(T(L("Desktop")), desktop, WidgetIcons.Desktop),
            new(T(L("Documents")), documents, WidgetIcons.FileLines),
            new(T(L("Downloads")), Path.Combine(home, "Downloads"), WidgetIcons.Download),
        ];
        return [.. folders.Where(static place => place.Path.Length > 0 && Directory.Exists(place.Path)),
            .. Drives(mountTable, T(L("System")))];
    }

    /// <summary>The block devices in a mount table; services such as FUSE and system partitions are left out.</summary>
    /// <param name="mountTable">The lines of the mount table.</param>
    /// <param name="systemName">The name of the root drive.</param>
    /// <returns>A place for each drive.</returns>
    public static IEnumerable<FilePlace> Drives(IEnumerable<string> mountTable, string systemName = "System") =>
        mountTable
        .Select(static line => line.Split(' '))
        .Where(static fields => fields.Length >= 2 && fields[0].StartsWith("/dev/", StringComparison.Ordinal))
        .Select(static fields => OctalEscape().Replace(fields[1], static escape =>
            ((char)Convert.ToInt32(escape.Groups[1].Value, 8)).ToString()))
        .Where(static mount => mount != "/boot" && !mount.StartsWith("/boot/", StringComparison.Ordinal)
                               && !mount.StartsWith("/snap/", StringComparison.Ordinal))
        .Distinct(StringComparer.Ordinal)
        .Select(mount => new FilePlace(mount == "/" ? systemName : Path.GetFileName(mount), mount));

    [GeneratedRegex(@"\\([0-7]{3})")]
    private static partial Regex OctalEscape();
}

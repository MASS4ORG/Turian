namespace Gaya.Plugin.Turian;

/// <summary>
/// The places the file dialog lists on Linux. Asking a mount whether it is ready can block forever when it is a stuck
/// FUSE service, and the dialog shows nothing until it has its places, so drives come from the mount table alone.
/// </summary>
static partial class StudioFilePlaces
{
    const string MountTable = "/proc/mounts";

    /// <summary>The places for this system, or null to keep the dialog's own defaults.</summary>
    /// <param name="localization">Translates the place names; null means English.</param>
    /// <returns>The places to offer.</returns>
    public static IReadOnlyList<FilePlace>? ForThisSystem(StudioLocalization? localization = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var text = localization ?? new StudioLocalization();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        FilePlace[] folders =
        [
            new(text.T("Home"), home, WidgetIcons.House),
            new(text.T("Desktop"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), WidgetIcons.Desktop),
            new(text.T("Documents"), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), WidgetIcons.FileLines),
            new(text.T("Downloads"), Path.Combine(home, "Downloads"), WidgetIcons.Download),
        ];
        var drives = File.Exists(MountTable) ? Drives(File.ReadLines(MountTable), text.T("System")) : [];
        return [.. folders.Where(static place => place.Path.Length > 0 && Directory.Exists(place.Path)), .. drives];
    }

    /// <summary>The block devices in a mount table; services such as FUSE and system partitions are left out.</summary>
    /// <param name="mountTable">The lines of the mount table.</param>
    /// <param name="systemName">The name of the root drive.</param>
    /// <returns>A place for each drive.</returns>
    internal static IEnumerable<FilePlace> Drives(IEnumerable<string> mountTable, string systemName = "System") => mountTable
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

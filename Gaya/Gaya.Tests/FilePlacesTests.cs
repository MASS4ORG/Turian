namespace Gaya.Tests;

/// <summary>The file dialog's places come from folders that exist and from the mount table's block devices alone.</summary>
public sealed class FilePlacesTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-places-{Guid.NewGuid():N}");

    /// <inheritdoc/>
    public FilePlacesTests() => Directory.CreateDirectory(Path.Combine(root, "Downloads"));

    /// <inheritdoc/>
    public void Dispose() => TestFiles.Delete(root);

    /// <summary>Services, system partitions and snaps are left out; the root is named and escaped spaces are decoded.</summary>
    [Fact]
    public void DrivesKeepBlockDevicesOnly()
    {
        string[] table =
        [
            "/dev/sda2 / ext4 rw 0 0",
            "/dev/sda1 /boot/efi vfat rw 0 0",
            "tmpfs /run tmpfs rw 0 0",
            "fuse.portal /run/user/1000/doc fuse rw 0 0",
            "/dev/loop3 /snap/core/1 squashfs ro 0 0",
            "/dev/sdb1 /media/me/My\\040Disk ext4 rw 0 0",
            "/dev/sdb1 /media/me/My\\040Disk ext4 rw 0 0",
            "short",
        ];

        var places = FilePlaces.Drives(table, "System").ToArray();

        Assert.Equal(["System", "My Disk"], places.Select(static place => place.Label));
        Assert.Equal(["/", "/media/me/My Disk"], places.Select(static place => place.Path));
    }

    /// <summary>Only folders that exist are offered, ahead of the drives, with their names translated.</summary>
    [Fact]
    public void ComposeOffersExistingFoldersThenDrives()
    {
        var localization = Substitute.For<IShellLocalization>();
        localization.T(Arg.Any<string>()).Returns(static call => "t:" + call.Arg<string>());

        var places = FilePlaces.Compose(localization, root, Path.Combine(root, "no-desktop"), string.Empty,
            ["/dev/sda2 / ext4 rw 0 0"]);

        Assert.Equal(["t:Home", "t:Downloads", "t:System"], places.Select(static place => place.Label));
    }

    /// <summary>The dialog gets its own places only where the system has a mount table to read them from.</summary>
    [Fact]
    public void PlacesAreAbsentOffLinux()
    {
        if (OperatingSystem.IsLinux())
        {
            Assert.NotNull(FilePlaces.ForThisSystem());
            return;
        }

        Assert.Null(FilePlaces.ForThisSystem());
    }
}

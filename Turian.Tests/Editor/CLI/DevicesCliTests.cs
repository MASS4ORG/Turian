namespace Turian.Tests;

/// <summary>Tests for the per-platform device listing printed by the devices command.</summary>
public class DevicesCliTests
{
    static IBuildPlatform Platform(string id, bool ready, string message, IReadOnlyList<BuildDevice>? devices)
    {
        var platform = Substitute.For<IBuildPlatform>();
        platform.Id.Returns(id);
        platform.CheckToolchain().Returns(new BuildPlatformStatus(ready, message));
        platform.Devices.Returns(devices);
        return platform;
    }

    static string[] Write(IBuildPlatform platform)
    {
        using var output = new StringWriter();
        typeof(global::Turian.Editor.CLI.Program)
            .GetMethod("WriteDevices", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [platform, output]);
        return output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>A ready platform lists each device by id and name, with no status line.</summary>
    [Fact]
    public void WriteDevices_ListsEveryDevice_WhenToolchainIsReady()
    {
        var platform = Platform("android", true, "ok",
            [new BuildDevice("pixel", "Pixel 9"), new BuildDevice("tab", "Tab")]);

        Assert.Equal(["android:", "  pixel\tPixel 9", "  tab\tTab"], Write(platform));
    }

    /// <summary>A platform that is not ready prints its status and says that no device is ready.</summary>
    [Fact]
    public void WriteDevices_PrintsStatusAndNoDeviceReady_WhenToolchainIsMissing()
    {
        var platform = Platform("ios", false, "Install Xcode.", []);

        Assert.Equal(["ios:", "  Install Xcode.", "  no device ready"], Write(platform));
    }

    /// <summary>A platform that reports no device list is treated as having none.</summary>
    [Fact]
    public void WriteDevices_TreatsMissingDeviceListAsEmpty()
    {
        var platform = Platform("desktop", true, "ok", null);

        Assert.Equal(["desktop:", "  no device ready"], Write(platform));
    }
}

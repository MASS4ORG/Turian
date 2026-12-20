using Turian.Editor.Studio;

namespace Turian.Tests;

/// <summary>Checks live desktop window gestures.</summary>
[Collection(SerialTests.Name)]
public sealed class AppearanceSettingsTests
{
    /// <summary>Studio selects XWayland when available and preserves an explicit backend choice.</summary>
    [Theory]
    [InlineData(true, ":0", null, true)]
    [InlineData(true, ":1", "1", false)]
    [InlineData(true, ":1", "0", false)]
    [InlineData(true, null, null, false)]
    [InlineData(true, "", null, false)]
    [InlineData(false, ":0", null, false)]
    public void DesktopBackendSupportsWindowMovement(bool linux, string? display, string? preference, bool selected)
    {
        var values = new Dictionary<string, string?> { ["DISPLAY"] = display, ["SILKNET_USE_WAYLAND"] = preference };
        var changes = 0;
        WindowPlatform.Configure(linux, key => values.GetValueOrDefault(key), (key, value) =>
        {
            values[key] = value;
            changes++;
        });
        Assert.Equal(selected ? "0" : preference, values["SILKNET_USE_WAYLAND"]);
        Assert.Equal(selected ? 1 : 0, changes);
    }
}

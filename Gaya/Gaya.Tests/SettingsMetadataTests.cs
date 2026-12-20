namespace Gaya.Tests;

/// <summary>Checks that settings pages take their configuration from the attribute alone.</summary>
public sealed class SettingsMetadataTests
{
    /// <summary>A project-scoped page with explicit identity and presentation metadata.</summary>
    [EditorSetting(" Custom/Tools ", Id = " custom.tools ", Description = "Tool preferences", Order = -3,
        Workspace = true, Hidden = true)]
    public sealed class CustomPage
    {
        /// <summary>A persisted option with a declared default.</summary>
        public int Count { get; set; } = 7;
    }

    /// <summary>A class with missing page configuration.</summary>
    public sealed class UnannotatedPage;

    /// <summary>A class with an invalid category path.</summary>
    [EditorSetting(" ")]
    public sealed class EmptyPathPage;

    /// <summary>All metadata is read from the class, including the storage scope and hidden state.</summary>
    [Fact]
    public void PageConfigurationComesFromItsAttribute()
    {
        var target = new CustomPage();
        var page = new SettingsPageDescriptor(target);
        Assert.Same(target, page.Target);
        Assert.Equal("custom.tools", page.Id);
        Assert.Equal("Custom/Tools", page.Path);
        Assert.Equal("Tools", page.Title);
        Assert.Equal("Tool preferences", page.Description);
        Assert.Equal(-3, page.Order);
        Assert.Equal(SettingsScope.Workspace, page.Scope);
        Assert.True(page.Hidden);
        target.Count = 19;
        Assert.Equal(7, page.Defaults[nameof(CustomPage.Count)]);
    }

    /// <summary>Registration rejects objects that do not declare a usable settings page.</summary>
    [Fact]
    public void InvalidSettingsCannotEnterTheRegistry()
    {
        Assert.Throws<ArgumentNullException>(static () => new SettingsPageDescriptor(null!));
        Assert.Throws<ArgumentException>(static () => new SettingsPageDescriptor(new UnannotatedPage()));
        Assert.Throws<ArgumentException>(static () => new SettingsPageDescriptor(new EmptyPathPage()));
        Assert.Throws<ArgumentNullException>(static () => new EditorSettingAttribute().IdFor(null!));
    }
}

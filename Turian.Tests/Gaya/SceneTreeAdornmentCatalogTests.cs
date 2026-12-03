namespace Turian.Tests;

/// <summary>Checks hierarchy adornment registration.</summary>
public sealed class SceneTreeAdornmentCatalogTests
{
    /// <summary>Registrations retain distinct identities and can be removed independently.</summary>
    [Fact]
    public void RegistrationHasStableDistinctIdentityAndDisposesIndependently()
    {
        var catalog = new SceneTreeAdornmentCatalog();
        var adornment = new SceneTreeAdornment { Controls = static (_, _) => { } };
        using var first = catalog.Add(adornment);
        using var second = catalog.Add(adornment);
        Assert.Equal(2, catalog.Entries.Count);
        Assert.NotEqual(catalog.Entries[0].Id, catalog.Entries[1].Id);
        first.Dispose();
        Assert.Single(catalog.Entries);
        first.Dispose();
        Assert.Single(catalog.Entries);
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Add(new SceneTreeAdornment { Width = float.NaN }));
    }
}

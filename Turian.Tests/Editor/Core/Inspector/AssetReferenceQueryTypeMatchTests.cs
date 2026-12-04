namespace Turian.Tests;

/// <summary>An asset record matches a requested asset type by its full or short name, or by a type it resolves to.</summary>
public sealed class AssetReferenceQueryTypeMatchTests
{
    static bool Match(string recordType, Type assetType) =>
        (bool)typeof(AssetReferenceQuery).GetMethod("IsAssetTypeMatch", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [recordType, assetType])!;

    /// <summary>A blank type name never matches anything.</summary>
    [Fact]
    public void BlankRecordTypeNeverMatches() => Assert.False(Match(" ", typeof(string)));

    /// <summary>The full name and the short name both identify the type; another name does not.</summary>
    [Fact]
    public void MatchesFullOrShortNames()
    {
        Assert.True(Match(typeof(string).FullName!, typeof(string)));
        Assert.True(Match(nameof(String), typeof(string)));
        Assert.False(Match(nameof(Int32), typeof(string)));
    }
}

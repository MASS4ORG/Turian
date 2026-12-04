namespace Turian.Tests;

/// <summary>A reference materializes an asset only when the catalog record names that asset's type.</summary>
public sealed class AssetReferenceCreateTests
{
    static DataAssetAsset? Create(AssetRecord record) =>
        (DataAssetAsset?)typeof(AssetReference<DataAssetAsset>).GetMethod("CreateAsset", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [record]);

    /// <summary>A record without a type name, or with another type's name, yields nothing.</summary>
    [Fact]
    public void RejectsRecordsOfOtherTypes()
    {
        Assert.Null(Create(new AssetRecord { AssetId = Guid.NewGuid(), AssetTypeName = " " }));
        Assert.Null(Create(new AssetRecord { AssetId = Guid.NewGuid(), AssetTypeName = nameof(Node) }));
    }

    /// <summary>A record of the referenced type becomes that asset, carrying the record's id and path.</summary>
    [Fact]
    public void CreatesTheAssetWithTheRecordsIdAndPath()
    {
        var id = Guid.NewGuid();

        var asset = Create(new AssetRecord
        {
            AssetId = id,
            AssetTypeName = nameof(DataAssetAsset),
            SourceRelativePath = "Assets/stats.dataasset",
        });

        Assert.NotNull(asset);
        Assert.Equal(id, asset.Id);
        Assert.Equal("Assets/stats.dataasset", asset.RelativePath);
    }
}

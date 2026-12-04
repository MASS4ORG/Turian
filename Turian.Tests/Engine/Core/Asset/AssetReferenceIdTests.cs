namespace Turian.Tests;

/// <summary>Tests for which asset id a saved asset reference reads back.</summary>
public class AssetReferenceIdTests
{
    static Guid ReadId(string json) =>
        JsonSerializer.Deserialize<AssetReference<TextureAsset>>(json, Serializer.JsonOptions)!.AssetId;

    /// <summary>A bare GUID string and an object's AssetId read the id; a null, missing or malformed id reads as empty.</summary>
    [Fact]
    public void ReadsTheIdFromAStringOrAnObject()
    {
        var id = Guid.NewGuid();

        Assert.Equal(id, ReadId($"\"{id}\""));
        Assert.Equal(id, ReadId($"{{\"AssetId\":\"{id}\"}}"));
        Assert.Equal(Guid.Empty, ReadId("{\"AssetId\":null}"));
        Assert.Equal(Guid.Empty, ReadId("{}"));
        Assert.Equal(Guid.Empty, ReadId("\"not-a-guid\""));
    }

    /// <summary>A number is not a reference, so it is rejected.</summary>
    [Fact]
    public void RejectsANumberAsAReference() =>
        Assert.Throws<JsonException>(static () => ReadId("42"));
}

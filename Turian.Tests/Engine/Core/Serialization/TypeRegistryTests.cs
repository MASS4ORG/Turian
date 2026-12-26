namespace Turian.Tests;

/// <summary>
/// Tests the <see cref="TypeRegistry"/> Guid &lt;-&gt; Type mapping that backs polymorphic JSON
/// serialization.
/// </summary>
public class TypeRegistryTests
{
    /// <summary>Legacy metadata can be read while serializers write the canonical identifier.</summary>
    [Fact]
    public void LegacyMetadataReadsAndWritesCanonicalId()
    {
        const string legacyId = "a3000000-0000-4000-8000-000000000006";
        var metadata = Serializer.LoadData<Asset>("""{ "__TypeId": "a3000000-0000-4000-8000-000000000006" }""");
        Assert.IsType<DataAssetAsset>(metadata);
        var currentId = TypeRegistry.GetIdOrThrow(typeof(DataAssetAsset));
        Assert.NotEqual(Guid.Parse(legacyId), currentId);
        Assert.Contains(currentId.ToString(), Serializer.Serialize(metadata), StringComparison.Ordinal);
        Assert.DoesNotContain(legacyId, Serializer.Serialize(metadata), StringComparison.Ordinal);
    }

    [TypeId("b0000000-0000-4000-8000-000000000001")]
    sealed class TaggedSampleA : IdObject;

    [TypeId("b0000000-0000-4000-8000-000000000002")]
    sealed class TaggedSampleB : IdObject;

    sealed class UntaggedSample : IdObject;

    // Used only by RegisterOverwritesPreviousMapping so the assertion does not pollute
    // mappings other tests rely on.
    sealed class OverwriteTargetX : IdObject;
    sealed class OverwriteTargetY : IdObject;

    /// <summary>Annotated types are discoverable by their stable id.</summary>
    [Fact]
    public void AnnotatedTypeResolvesById()
    {
        var resolved = TypeRegistry.GetTypeOrThrow(Guid.Parse("b0000000-0000-4000-8000-000000000001"));
        Assert.Equal(typeof(TaggedSampleA), resolved);
    }

    /// <summary>Annotated types report their declared id back through the registry.</summary>
    [Fact]
    public void AnnotatedTypeReportsItsId()
    {
        var id = TypeRegistry.GetIdOrThrow(typeof(TaggedSampleB));
        Assert.Equal(Guid.Parse("b0000000-0000-4000-8000-000000000002"), id);
    }

    [TypeId("b0000000-0000-4000-8000-000000000003")]
    sealed class ScriptKey : ITagKey;

    /// <summary>A typed key keeps its declared id when its script's asset id is registered for it.</summary>
    [Fact]
    public void KeyIdIsTheDeclaredOne()
    {
        TypeRegistry.Register(Guid.Parse("b0000000-0000-4000-8000-000000000004"), typeof(ScriptKey));
        Assert.Equal(Guid.Parse("b0000000-0000-4000-8000-000000000003"), TypeRegistry.GetKeyIdOrThrow(typeof(ScriptKey)));
    }

    /// <summary>Looking up an unknown id returns false.</summary>
    [Fact]
    public void TryGetTypeReturnsFalseForUnknownId()
    {
        var found = TypeRegistry.TryGetType(Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff"), out var type);
        Assert.False(found);
        Assert.Null(type);
    }

    /// <summary>Asking for the id of an untagged type throws a clear, actionable error.</summary>
    [Fact]
    public void UnannotatedTypeThrowsOnGetId()
    {
        var ex = Assert.Throws<InvalidOperationException>(static () => TypeRegistry.GetIdOrThrow(typeof(UntaggedSample)));
        Assert.Contains("[TypeId", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>Empty Guids cannot be registered (would defeat polymorphism).</summary>
    [Fact]
    public void RegisterEmptyGuidThrows()
    {
        Assert.Throws<ArgumentException>(static () => TypeRegistry.Register(Guid.Empty, typeof(TaggedSampleA)));
    }

    /// <summary>Re-registering the same id with a new type wins (hot-reload semantics).</summary>
    [Fact]
    public void RegisterOverwritesPreviousMapping()
    {
        var id = Guid.Parse("b0000000-0000-4000-8000-00000000aaaa");
        TypeRegistry.Register(id, typeof(OverwriteTargetX));
        TypeRegistry.Register(id, typeof(OverwriteTargetY));
        Assert.Equal(typeof(OverwriteTargetY), TypeRegistry.GetTypeOrThrow(id));
    }
}

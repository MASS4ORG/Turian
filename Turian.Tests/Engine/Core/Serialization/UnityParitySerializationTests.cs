namespace Turian.Tests;

/// <summary>The Turian counterparts of SerializeField, NonSerialized, SerializeReference and FormerlySerializedAs.</summary>
public class UnityParitySerializationTests
{
    [JsonDerivedType(typeof(Circle), "circle")]
    internal class Shape;

    internal sealed class Circle : Shape
    {
        public float Radius { get; set; }
    }

    internal class ParityBase : Component
    {
        [JsonInclude] int inherited = 1;

        internal int Inherited { get => inherited; set => inherited = value; }
    }

    [TypeId("c7000007-0000-4000-8000-000000000001")]
    internal sealed class Parity : ParityBase
    {
        [JsonInclude] int hidden = 1;

        [NonSerialized] public int Skipped = 1;

        [FormerlySerializedAs("Speed")] public float Velocity = 1f;

        public Shape? Shape;

        internal int Hidden { get => hidden; set => hidden = value; }
    }

    /// <summary>Private opted-in, inherited and polymorphic members survive a save; non-serialized ones do not.</summary>
    [Fact]
    public void AComponentRoundTripsOptedInPrivateAndPolymorphicMembers()
    {
        var source = new Parity { Hidden = 7, Inherited = 8, Skipped = 9, Shape = new Circle { Radius = 2f } };

        var json = JsonSerializer.Serialize<Component>(source, Serializer.JsonOptions);
        var loaded = Assert.IsType<Parity>(JsonSerializer.Deserialize<Component>(json, Serializer.JsonOptions));

        Assert.Equal(7, loaded.Hidden);
        Assert.Equal(8, loaded.Inherited);
        Assert.Equal(1, loaded.Skipped);
        Assert.Equal(2f, Assert.IsType<Circle>(loaded.Shape).Radius);
    }

    /// <summary>A renamed member reads the value saved under its old name.</summary>
    [Fact]
    public void AValueSavedUnderAFormerNameLoads()
    {
        var json = JsonSerializer.Serialize<Component>(new Parity { Velocity = 5f }, Serializer.JsonOptions)
            .Replace("\"Velocity\"", "\"Speed\"", StringComparison.Ordinal);

        var loaded = Assert.IsType<Parity>(JsonSerializer.Deserialize<Component>(json, Serializer.JsonOptions));

        Assert.Equal(5f, loaded.Velocity, 3);
    }
}

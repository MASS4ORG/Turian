namespace Turian.Tests;

/// <summary>
/// Tests for the integer <see cref="Vector3Int"/> math type.
/// </summary>
public class Vector3IntTests
{
    /// <summary>Constructors store components, and the single-value and Vector2 constructors set them.</summary>
    [Fact]
    public void ConstructorsSetComponents()
    {
        Assert.Equal(3, new Vector3Int(3, -4, 5).X);
        Assert.Equal(-4, new Vector3Int(3, -4, 5).Y);
        Assert.Equal(5, new Vector3Int(3, -4, 5).Z);
        Assert.Equal(new Vector3Int(7, 7, 7), new Vector3Int(7));
        Assert.Equal(new Vector3Int(new Vector2Int(2, 3), 4), new Vector3Int(2, 3, 4));
        Assert.Equal(new Vector3Int(0, 0, 0), Vector3Int.Zero);
        Assert.Equal(new Vector3Int(1, 0, 0), Vector3Int.UnitX);
        Assert.Equal(new Vector3Int(0, 1, 0), Vector3Int.UnitY);
        Assert.Equal(new Vector3Int(0, 0, 1), Vector3Int.UnitZ);
        Assert.Equal(new Vector3Int(1, 1, 1), Vector3Int.One);
    }

    /// <summary>Addition, subtraction and negation work component-wise.</summary>
    [Fact]
    public void AdditiveOperatorsAreComponentWise()
    {
        var a = new Vector3Int(5, -2, 7);
        var b = new Vector3Int(1, 4, -3);

        Assert.Equal(new Vector3Int(6, 2, 4), a + b);
        Assert.Equal(new Vector3Int(4, -6, 10), a - b);
        Assert.Equal(new Vector3Int(-5, 2, -7), -a);
        Assert.Equal(a, +a);
    }

    /// <summary>Scalar and component-wise multiplication and division.</summary>
    [Fact]
    public void MultiplicativeOperatorsAndDivision()
    {
        var a = new Vector3Int(6, -9, 10);
        var b = new Vector3Int(2, 3, -5);

        Assert.Equal(new Vector3Int(12, -18, 20), a * 2);
        Assert.Equal(new Vector3Int(12, -18, 20), 2 * a);
        Assert.Equal(new Vector3Int(12, -27, -50), a * b);
        Assert.Equal(new Vector3Int(3, -4, 5), a / 2);
        Assert.Equal(new Vector3Int(3, -3, -2), a / b);
    }

    /// <summary>Division by a zero component throws, as integer division does.</summary>
    [Fact]
    public void DivideByZeroThrows()
    {
        var a = new Vector3Int(1, 1, 1);
        Assert.Throws<DivideByZeroException>(() => a / new Vector3Int(1, 0, 1));
    }

    /// <summary>Min, Max and Clamp operate per component.</summary>
    [Fact]
    public void MinMaxClampPerComponent()
    {
        var a = new Vector3Int(1, 9, -6);
        var b = new Vector3Int(4, 2, -2);

        Assert.Equal(new Vector3Int(1, 2, -6), Vector3Int.Min(a, b));
        Assert.Equal(new Vector3Int(4, 9, -2), Vector3Int.Max(a, b));
        Assert.Equal(
            new Vector3Int(2, 5, 0),
            Vector3Int.Clamp(new Vector3Int(-3, 5, 9), new Vector3Int(2, 0, -1), new Vector3Int(8, 5, 0))
        );
    }

    /// <summary>Abs, Dot and LengthSquared use integer math.</summary>
    [Fact]
    public void AbsDotAndLengthSquared()
    {
        Assert.Equal(new Vector3Int(3, 4, 5), Vector3Int.Abs(new Vector3Int(-3, 4, -5)));
        Assert.Equal(32L, Vector3Int.Dot(new Vector3Int(1, 2, 3), new Vector3Int(4, 5, 6)));
        Assert.Equal(50L, new Vector3Int(3, 4, 5).LengthSquared());
    }

    /// <summary>Cross follows the right-handed rule and is orthogonal to both inputs.</summary>
    [Fact]
    public void CrossIsRightHandedAndOrthogonal()
    {
        Assert.Equal(Vector3Int.UnitZ, Vector3Int.Cross(Vector3Int.UnitX, Vector3Int.UnitY));
        Assert.Equal(Vector3Int.UnitX, Vector3Int.Cross(Vector3Int.UnitY, Vector3Int.UnitZ));
        Assert.Equal(-Vector3Int.UnitY, Vector3Int.Cross(Vector3Int.UnitX, Vector3Int.UnitZ));

        var a = new Vector3Int(2, -3, 4);
        var b = new Vector3Int(-5, 6, 1);
        var cross = Vector3Int.Cross(a, b);
        Assert.Equal(new Vector3Int(-27, -22, -3), cross);
        Assert.Equal(0L, Vector3Int.Dot(cross, a));
        Assert.Equal(0L, Vector3Int.Dot(cross, b));
    }

    /// <summary>Large components do not overflow in the dot product or squared length.</summary>
    [Fact]
    public void LargeComponentsDoNotOverflowInLong()
    {
        var v = new Vector3Int(int.MaxValue, int.MaxValue, 1);
        Assert.Equal(2L * int.MaxValue * int.MaxValue + 1, v.LengthSquared());
    }

    /// <summary>Equality and hashing are component-wise.</summary>
    [Fact]
    public void EqualityAndHashCodeAreComponentWise()
    {
        var a = new Vector3Int(2, 3, 4);
        var b = new Vector3Int(2, 3, 4);

        Assert.True(a == b);
        Assert.False(a != b);
        Assert.True(a.Equals((object)b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(a.Equals(new Vector3Int(2, 3, 5)));
    }

    /// <summary>ToString uses the "(X, Y, Z)" form.</summary>
    [Fact]
    public void ToStringUsesParenthesizedForm()
    {
        Assert.Equal("(-1, 20, 3)", new Vector3Int(-1, 20, 3).ToString());
    }

    /// <summary>Converts to System.Numerics.Vector3 and widens from Vector3Short.</summary>
    [Fact]
    public void ConvertsToVector3AndWidensFromShort()
    {
        System.Numerics.Vector3 f = new Vector3Int(2, -3, 4);
        Vector3Int widened = new Vector3Short(5, -6, 7);

        Assert.Equal(new System.Numerics.Vector3(2f, -3f, 4f), f);
        Assert.Equal(new Vector3Int(5, -6, 7), widened);
    }

    /// <summary>A vector survives a JSON round-trip through the engine serializer.</summary>
    [Fact]
    public void SerializerRoundTrips()
    {
        var value = new Vector3Int(-12, 345, 6);
        var json = Serializer.Serialize(value);
        Assert.Equal(value, Serializer.LoadData<Vector3Int>(json));
    }
}

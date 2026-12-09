namespace Turian.Tests;

/// <summary>
/// Tests for the integer <see cref="Vector2Int"/> math type.
/// </summary>
public class Vector2IntTests
{
    /// <summary>Constructors store components, and the single-value constructor sets both.</summary>
    [Fact]
    public void ConstructorsSetComponents()
    {
        Assert.Equal(3, new Vector2Int(3, -4).X);
        Assert.Equal(-4, new Vector2Int(3, -4).Y);
        Assert.Equal(new Vector2Int(7, 7), new Vector2Int(7));
        Assert.Equal(0, Vector2Int.Zero.X);
        Assert.Equal(new Vector2Int(1, 0), Vector2Int.UnitX);
        Assert.Equal(new Vector2Int(0, 1), Vector2Int.UnitY);
        Assert.Equal(new Vector2Int(1, 1), Vector2Int.One);
    }

    /// <summary>Addition, subtraction and negation work component-wise.</summary>
    [Fact]
    public void AdditiveOperatorsAreComponentWise()
    {
        var a = new Vector2Int(5, -2);
        var b = new Vector2Int(1, 4);

        Assert.Equal(new Vector2Int(6, 2), a + b);
        Assert.Equal(new Vector2Int(4, -6), a - b);
        Assert.Equal(new Vector2Int(-5, 2), -a);
        Assert.Equal(a, +a);
    }

    /// <summary>Scalar and component-wise multiplication and division.</summary>
    [Fact]
    public void MultiplicativeOperatorsAndDivision()
    {
        var a = new Vector2Int(6, -9);
        var b = new Vector2Int(2, 3);

        Assert.Equal(new Vector2Int(12, -18), a * 2);
        Assert.Equal(new Vector2Int(12, -18), 2 * a);
        Assert.Equal(new Vector2Int(12, -27), a * b);
        Assert.Equal(new Vector2Int(3, -4), a / 2);
        Assert.Equal(new Vector2Int(3, -3), a / b);
    }

    /// <summary>Division by a zero component throws, as integer division does.</summary>
    [Fact]
    public void DivideByZeroThrows()
    {
        var a = new Vector2Int(1, 1);
        Assert.Throws<DivideByZeroException>(() => a / new Vector2Int(1, 0));
    }

    /// <summary>Min, Max and Clamp operate per component.</summary>
    [Fact]
    public void MinMaxClampPerComponent()
    {
        var a = new Vector2Int(1, 9);
        var b = new Vector2Int(4, 2);

        Assert.Equal(new Vector2Int(1, 2), Vector2Int.Min(a, b));
        Assert.Equal(new Vector2Int(4, 9), Vector2Int.Max(a, b));
        Assert.Equal(
            new Vector2Int(2, 5),
            Vector2Int.Clamp(new Vector2Int(-3, 5), new Vector2Int(2, 0), new Vector2Int(8, 5))
        );
    }

    /// <summary>Abs, Dot and LengthSquared use integer math.</summary>
    [Fact]
    public void AbsDotAndLengthSquared()
    {
        Assert.Equal(new Vector2Int(3, 4), Vector2Int.Abs(new Vector2Int(-3, 4)));
        Assert.Equal(11L, Vector2Int.Dot(new Vector2Int(1, 2), new Vector2Int(3, 4)));
        Assert.Equal(25L, new Vector2Int(3, 4).LengthSquared());
    }

    /// <summary>Large components do not overflow in the dot product or squared length.</summary>
    [Fact]
    public void LargeComponentsDoNotOverflowInLong()
    {
        var v = new Vector2Int(int.MaxValue, int.MaxValue);
        Assert.Equal((long)int.MaxValue * int.MaxValue * 2, v.LengthSquared());
    }

    /// <summary>Equality and hashing are component-wise.</summary>
    [Fact]
    public void EqualityAndHashCodeAreComponentWise()
    {
        var a = new Vector2Int(2, 3);
        var b = new Vector2Int(2, 3);

        Assert.True(a == b);
        Assert.False(a != b);
        Assert.True(a.Equals((object)b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(a.Equals(new Vector2Int(3, 2)));
    }

    /// <summary>ToString uses the "(X, Y)" form.</summary>
    [Fact]
    public void ToStringUsesParenthesizedForm()
    {
        Assert.Equal("(-1, 20)", new Vector2Int(-1, 20).ToString());
    }

    /// <summary>Converts to System.Numerics.Vector2 and widens from Vector2Short.</summary>
    [Fact]
    public void ConvertsToVector2AndWidensFromShort()
    {
        System.Numerics.Vector2 f = new Vector2Int(2, -3);
        Vector2Int widened = new Vector2Short(5, -6);

        Assert.Equal(new System.Numerics.Vector2(2f, -3f), f);
        Assert.Equal(new Vector2Int(5, -6), widened);
    }

    /// <summary>Narrowing to Vector2Short is explicit and wraps components outside the short range.</summary>
    [Fact]
    public void NarrowingToShortIsExplicitAndWraps()
    {
        var narrowed = (Vector2Short)new Vector2Int(70000, -2);
        Assert.Equal(new Vector2Short(unchecked((short)70000), -2), narrowed);
    }

    /// <summary>A vector survives a JSON round-trip through the engine serializer.</summary>
    [Fact]
    public void SerializerRoundTrips()
    {
        var value = new Vector2Int(-12, 345);
        var json = Serializer.Serialize(value);
        Assert.Equal(value, Serializer.LoadData<Vector2Int>(json));
    }
}

namespace Turian.Tests;

/// <summary>
/// Tests for the 16-bit <see cref="Vector2Short"/> math type, focusing on wrap-around behavior.
/// </summary>
public class Vector2ShortTests
{
    /// <summary>Constructors store components, and the single-value constructor sets both.</summary>
    [Fact]
    public void ConstructorsSetComponents()
    {
        Assert.Equal(-4, new Vector2Short(3, -4).Y);
        Assert.Equal(new Vector2Short(7, 7), new Vector2Short(7));
        Assert.Equal(new Vector2Short(1, 0), Vector2Short.UnitX);
        Assert.Equal(new Vector2Short(0, 1), Vector2Short.UnitY);
        Assert.Equal(new Vector2Short(1, 1), Vector2Short.One);
        Assert.Equal(Vector2Short.Zero, new Vector2Short(0));
    }

    /// <summary>Addition, subtraction and negation work component-wise.</summary>
    [Fact]
    public void AdditiveOperatorsAreComponentWise()
    {
        var a = new Vector2Short(5, -2);
        var b = new Vector2Short(1, 4);

        Assert.Equal(new Vector2Short(6, 2), a + b);
        Assert.Equal(new Vector2Short(4, -6), a - b);
        Assert.Equal(new Vector2Short(-5, 2), -a);
        Assert.Equal(a, +a);
    }

    /// <summary>Scalar, component-wise multiplication and division.</summary>
    [Fact]
    public void MultiplicativeOperatorsAndDivision()
    {
        var a = new Vector2Short(6, -9);
        var b = new Vector2Short(2, 3);

        Assert.Equal(new Vector2Short(12, -18), a * 2);
        Assert.Equal(new Vector2Short(12, -18), 2 * a);
        Assert.Equal(new Vector2Short(12, -27), a * b);
        Assert.Equal(new Vector2Short(3, -4), a / 2);
        Assert.Equal(new Vector2Short(3, -3), a / b);
    }

    /// <summary>Addition past short.MaxValue wraps like unchecked short math.</summary>
    [Fact]
    public void AdditionWrapsOnOverflow()
    {
        var max = new Vector2Short(short.MaxValue, 0);
        var one = new Vector2Short(1, 0);

        Assert.Equal(short.MinValue, (max + one).X);
    }

    /// <summary>Subtraction below short.MinValue and multiplication past the range wrap.</summary>
    [Fact]
    public void SubtractionAndMultiplicationWrapOnOverflow()
    {
        var min = new Vector2Short(short.MinValue, 0);
        var big = new Vector2Short(300, 0);
        var two = (short)2;

        Assert.Equal(short.MaxValue, (min - new Vector2Short(1, 0)).X);
        Assert.Equal(unchecked((short)(300 * 300)), (big * big).X);
        Assert.Equal(short.MinValue, (min * new Vector2Short(-1, 0)).X);
        Assert.Equal(unchecked((short)(300 * 2)), (big * two).X);
    }

    /// <summary>Negating short.MinValue wraps back to short.MinValue.</summary>
    [Fact]
    public void NegatingMinValueWraps()
    {
        var min = new Vector2Short(short.MinValue, 1);
        Assert.Equal(short.MinValue, (-min).X);
    }

    /// <summary>Min, Max and Clamp operate per component.</summary>
    [Fact]
    public void MinMaxClampPerComponent()
    {
        var a = new Vector2Short(1, 9);
        var b = new Vector2Short(4, 2);

        Assert.Equal(new Vector2Short(1, 2), Vector2Short.Min(a, b));
        Assert.Equal(new Vector2Short(4, 9), Vector2Short.Max(a, b));
        Assert.Equal(
            new Vector2Short(2, 5),
            Vector2Short.Clamp(new Vector2Short(-3, 5), new Vector2Short(2, 0), new Vector2Short(8, 5))
        );
    }

    /// <summary>Abs keeps short.MinValue at short.MinValue and Dot and LengthSquared use 64-bit math.</summary>
    [Fact]
    public void AbsDotAndLengthSquared()
    {
        Assert.Equal(new Vector2Short(3, 4), Vector2Short.Abs(new Vector2Short(-3, 4)));
        Assert.Equal(short.MinValue, Vector2Short.Abs(new Vector2Short(short.MinValue, 0)).X);
        Assert.Equal(11L, Vector2Short.Dot(new Vector2Short(1, 2), new Vector2Short(3, 4)));
        Assert.Equal(25L, new Vector2Short(3, -4).LengthSquared());
        Assert.Equal(2L * 1073741824L, new Vector2Short(short.MinValue, short.MinValue).LengthSquared());
    }

    /// <summary>Equality and hashing are component-wise.</summary>
    [Fact]
    public void EqualityAndHashCodeAreComponentWise()
    {
        var a = new Vector2Short(2, 3);
        var b = new Vector2Short(2, 3);

        Assert.True(a == b);
        Assert.True(a != new Vector2Short(3, 2));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    /// <summary>ToString uses the "(X, Y)" form.</summary>
    [Fact]
    public void ToStringUsesParenthesizedForm()
    {
        Assert.Equal("(-1, 20)", new Vector2Short(-1, 20).ToString());
    }

    /// <summary>Widens implicitly to Vector2Int and narrows explicitly back, wrapping out-of-range values.</summary>
    [Fact]
    public void ConvertsBetweenShortAndInt()
    {
        Vector2Int widened = new Vector2Short(-5, 6);
        Assert.Equal(new Vector2Int(-5, 6), widened);

        var narrowed = (Vector2Short)new Vector2Int(70000, -2);
        Assert.Equal(new Vector2Short(unchecked((short)70000), -2), narrowed);
    }

    /// <summary>A vector survives a JSON round-trip through the engine serializer.</summary>
    [Fact]
    public void SerializerRoundTrips()
    {
        var value = new Vector2Short(-12, 345);
        var json = Serializer.Serialize(value);
        Assert.Equal(value, Serializer.LoadData<Vector2Short>(json));
    }
}

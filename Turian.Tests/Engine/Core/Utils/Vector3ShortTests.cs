namespace Turian.Tests;

/// <summary>
/// Tests for the 16-bit <see cref="Vector3Short"/> math type, focusing on wrap-around behavior.
/// </summary>
public class Vector3ShortTests
{
    /// <summary>Constructors store components, and the single-value and Vector2 constructors set them.</summary>
    [Fact]
    public void ConstructorsSetComponents()
    {
        Assert.Equal(-4, new Vector3Short(3, -4, 5).Y);
        Assert.Equal(5, new Vector3Short(3, -4, 5).Z);
        Assert.Equal(new Vector3Short(7, 7, 7), new Vector3Short(7));
        Assert.Equal(new Vector3Short(new Vector2Short(2, 3), 4), new Vector3Short(2, 3, 4));
        Assert.Equal(new Vector3Short(1, 0, 0), Vector3Short.UnitX);
        Assert.Equal(new Vector3Short(0, 1, 0), Vector3Short.UnitY);
        Assert.Equal(new Vector3Short(0, 0, 1), Vector3Short.UnitZ);
        Assert.Equal(new Vector3Short(1, 1, 1), Vector3Short.One);
        Assert.Equal(Vector3Short.Zero, new Vector3Short(0));
    }

    /// <summary>Addition, subtraction and negation work component-wise.</summary>
    [Fact]
    public void AdditiveOperatorsAreComponentWise()
    {
        var a = new Vector3Short(5, -2, 7);
        var b = new Vector3Short(1, 4, -3);

        Assert.Equal(new Vector3Short(6, 2, 4), a + b);
        Assert.Equal(new Vector3Short(4, -6, 10), a - b);
        Assert.Equal(new Vector3Short(-5, 2, -7), -a);
        Assert.Equal(a, +a);
    }

    /// <summary>Scalar, component-wise multiplication and division.</summary>
    [Fact]
    public void MultiplicativeOperatorsAndDivision()
    {
        var a = new Vector3Short(6, -9, 10);
        var b = new Vector3Short(2, 3, -5);

        Assert.Equal(new Vector3Short(12, -18, 20), a * 2);
        Assert.Equal(new Vector3Short(12, -18, 20), 2 * a);
        Assert.Equal(new Vector3Short(12, -27, -50), a * b);
        Assert.Equal(new Vector3Short(3, -4, 5), a / 2);
        Assert.Equal(new Vector3Short(3, -3, -2), a / b);
    }

    /// <summary>Addition past short.MaxValue wraps like unchecked short math.</summary>
    [Fact]
    public void AdditionWrapsOnOverflow()
    {
        var max = new Vector3Short(short.MaxValue, 0, 0);
        var one = new Vector3Short(1, 0, 0);

        Assert.Equal(short.MinValue, (max + one).X);
    }

    /// <summary>Subtraction below short.MinValue and multiplication past the range wrap.</summary>
    [Fact]
    public void SubtractionAndMultiplicationWrapOnOverflow()
    {
        var min = new Vector3Short(short.MinValue, 0, 0);
        var big = new Vector3Short(300, 0, 0);
        var two = (short)2;

        Assert.Equal(short.MaxValue, (min - new Vector3Short(1, 0, 0)).X);
        Assert.Equal(unchecked((short)(300 * 300)), (big * big).X);
        Assert.Equal(short.MinValue, (min * new Vector3Short(-1, 0, 0)).X);
        Assert.Equal(unchecked((short)(300 * 2)), (big * two).X);
    }

    /// <summary>Negating short.MinValue wraps back to short.MinValue.</summary>
    [Fact]
    public void NegatingMinValueWraps()
    {
        var min = new Vector3Short(short.MinValue, 1, 1);
        Assert.Equal(short.MinValue, (-min).X);
    }

    /// <summary>Min, Max and Clamp operate per component.</summary>
    [Fact]
    public void MinMaxClampPerComponent()
    {
        var a = new Vector3Short(1, 9, -6);
        var b = new Vector3Short(4, 2, -2);

        Assert.Equal(new Vector3Short(1, 2, -6), Vector3Short.Min(a, b));
        Assert.Equal(new Vector3Short(4, 9, -2), Vector3Short.Max(a, b));
        Assert.Equal(
            new Vector3Short(2, 5, 0),
            Vector3Short.Clamp(new Vector3Short(-3, 5, 9), new Vector3Short(2, 0, -1), new Vector3Short(8, 5, 0))
        );
    }

    /// <summary>Abs keeps short.MinValue at short.MinValue and Dot and LengthSquared use 64-bit math.</summary>
    [Fact]
    public void AbsDotAndLengthSquared()
    {
        Assert.Equal(new Vector3Short(3, 4, 5), Vector3Short.Abs(new Vector3Short(-3, 4, -5)));
        Assert.Equal(short.MinValue, Vector3Short.Abs(new Vector3Short(short.MinValue, 0, 0)).X);
        Assert.Equal(32L, Vector3Short.Dot(new Vector3Short(1, 2, 3), new Vector3Short(4, 5, 6)));
        Assert.Equal(50L, new Vector3Short(3, -4, 5).LengthSquared());
        Assert.Equal(3L * 1073741824L, new Vector3Short(short.MinValue, short.MinValue, short.MinValue).LengthSquared());
    }

    /// <summary>Cross follows the right-handed rule, and components wrap to 16 bits.</summary>
    [Fact]
    public void CrossIsRightHandedAndWraps()
    {
        Assert.Equal(Vector3Short.UnitZ, Vector3Short.Cross(Vector3Short.UnitX, Vector3Short.UnitY));
        Assert.Equal(-Vector3Short.UnitY, Vector3Short.Cross(Vector3Short.UnitX, Vector3Short.UnitZ));
        Assert.Equal(
            new Vector3Short(-27, -22, -3),
            Vector3Short.Cross(new Vector3Short(2, -3, 4), new Vector3Short(-5, 6, 1))
        );
        Assert.Equal(
            unchecked((short)(300 * 300)),
            Vector3Short.Cross(new Vector3Short(0, 300, 0), new Vector3Short(0, 0, 300)).X
        );
    }

    /// <summary>Equality and hashing are component-wise.</summary>
    [Fact]
    public void EqualityAndHashCodeAreComponentWise()
    {
        var a = new Vector3Short(2, 3, 4);
        var b = new Vector3Short(2, 3, 4);

        Assert.True(a == b);
        Assert.True(a != new Vector3Short(3, 2, 4));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    /// <summary>ToString uses the "(X, Y, Z)" form.</summary>
    [Fact]
    public void ToStringUsesParenthesizedForm()
    {
        Assert.Equal("(-1, 20, 3)", new Vector3Short(-1, 20, 3).ToString());
    }

    /// <summary>Widens implicitly to Vector3Int and narrows explicitly back, wrapping out-of-range values.</summary>
    [Fact]
    public void ConvertsBetweenShortAndInt()
    {
        Vector3Int widened = new Vector3Short(-5, 6, 7);
        Assert.Equal(new Vector3Int(-5, 6, 7), widened);

        var narrowed = (Vector3Short)new Vector3Int(70000, -2, 3);
        Assert.Equal(new Vector3Short(unchecked((short)70000), -2, 3), narrowed);
    }

    /// <summary>A vector survives a JSON round-trip through the engine serializer.</summary>
    [Fact]
    public void SerializerRoundTrips()
    {
        var value = new Vector3Short(-12, 345, 6);
        var json = Serializer.Serialize(value);
        Assert.Equal(value, Serializer.LoadData<Vector3Short>(json));
    }
}

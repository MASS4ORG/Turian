namespace Turian.Engine.Core;

/// <summary>
/// A two-component 16-bit integer vector for compact tile and sprite-sheet coordinates, shaped like
/// <see cref="System.Numerics.Vector2"/>. Arithmetic wraps on overflow, as default C# short math does.
/// </summary>
public readonly record struct Vector2Short
{
    /// <summary>Creates a vector from its components.</summary>
    /// <param name="x">The X component.</param>
    /// <param name="y">The Y component.</param>
    public Vector2Short(short x, short y)
    {
        X = x;
        Y = y;
    }

    /// <summary>Creates a vector with both components set to the same value.</summary>
    /// <param name="value">The value for X and Y.</param>
    public Vector2Short(short value)
        : this(value, value) { }

    /// <summary>The X component.</summary>
    public short X { get; init; }

    /// <summary>The Y component.</summary>
    public short Y { get; init; }

    /// <summary>Gets the vector (0, 0).</summary>
    public static Vector2Short Zero => new(0, 0);

    /// <summary>Gets the vector (1, 1).</summary>
    public static Vector2Short One => new(1, 1);

    /// <summary>Gets the vector (1, 0).</summary>
    public static Vector2Short UnitX => new(1, 0);

    /// <summary>Gets the vector (0, 1).</summary>
    public static Vector2Short UnitY => new(0, 1);

    /// <inheritdoc/>
    public override string ToString() => $"({X}, {Y})";

    /// <summary>Adds two vectors component-wise, wrapping on overflow.</summary>
    public static Vector2Short operator +(Vector2Short left, Vector2Short right) =>
        new((short)(left.X + right.X), (short)(left.Y + right.Y));

    /// <summary>Subtracts two vectors component-wise, wrapping on overflow.</summary>
    public static Vector2Short operator -(Vector2Short left, Vector2Short right) =>
        new((short)(left.X - right.X), (short)(left.Y - right.Y));

    /// <summary>Returns the vector unchanged.</summary>
    public static Vector2Short operator +(Vector2Short value) => value;

    /// <summary>Negates both components, wrapping on overflow.</summary>
    public static Vector2Short operator -(Vector2Short value) =>
        new((short)-value.X, (short)-value.Y);

    /// <summary>Multiplies both components by a scalar, wrapping on overflow.</summary>
    public static Vector2Short operator *(Vector2Short value, short scalar) =>
        new((short)(value.X * scalar), (short)(value.Y * scalar));

    /// <summary>Multiplies both components by a scalar, wrapping on overflow.</summary>
    public static Vector2Short operator *(short scalar, Vector2Short value) => value * scalar;

    /// <summary>Multiplies two vectors component-wise, wrapping on overflow.</summary>
    public static Vector2Short operator *(Vector2Short left, Vector2Short right) =>
        new((short)(left.X * right.X), (short)(left.Y * right.Y));

    /// <summary>Divides both components by a scalar, truncating toward zero.</summary>
    public static Vector2Short operator /(Vector2Short value, short scalar) =>
        new((short)(value.X / scalar), (short)(value.Y / scalar));

    /// <summary>Divides two vectors component-wise, truncating toward zero.</summary>
    public static Vector2Short operator /(Vector2Short left, Vector2Short right) =>
        new((short)(left.X / right.X), (short)(left.Y / right.Y));

    /// <summary>Returns the component-wise minimum of two vectors.</summary>
    public static Vector2Short Min(Vector2Short left, Vector2Short right) =>
        new(Math.Min(left.X, right.X), Math.Min(left.Y, right.Y));

    /// <summary>Returns the component-wise maximum of two vectors.</summary>
    public static Vector2Short Max(Vector2Short left, Vector2Short right) =>
        new(Math.Max(left.X, right.X), Math.Max(left.Y, right.Y));

    /// <summary>Clamps each component of <paramref name="value"/> to the range [min, max].</summary>
    public static Vector2Short Clamp(Vector2Short value, Vector2Short min, Vector2Short max) =>
        new(Math.Clamp(value.X, min.X, max.X), Math.Clamp(value.Y, min.Y, max.Y));

    /// <summary>Returns the component-wise absolute value; <see cref="short.MinValue"/> wraps to itself.</summary>
    public static Vector2Short Abs(Vector2Short value) =>
        new((short)(value.X < 0 ? -value.X : value.X), (short)(value.Y < 0 ? -value.Y : value.Y));

    /// <summary>Returns the dot product in 64-bit, since two products of shorts can exceed <see cref="int"/>.</summary>
    public static long Dot(Vector2Short left, Vector2Short right) =>
        ((long)left.X * right.X) + ((long)left.Y * right.Y);

    /// <summary>Returns the squared length in 64-bit with no floating point.</summary>
    public readonly long LengthSquared() => Dot(this, this);

    /// <summary>Widens to <see cref="Vector2Int"/>; this never loses data.</summary>
    public static implicit operator Vector2Int(Vector2Short value) => new(value.X, value.Y);

    /// <summary>Narrows to <see cref="Vector2Short"/>; components outside the short range wrap.</summary>
    public static explicit operator Vector2Short(Vector2Int value) =>
        new((short)value.X, (short)value.Y);
}

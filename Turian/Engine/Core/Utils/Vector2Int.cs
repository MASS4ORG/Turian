namespace Turian.Engine.Core;

/// <summary>
/// A two-component integer vector for grid cells, pixel offsets and counts, shaped like
/// <see cref="System.Numerics.Vector2"/> but without its single-precision SIMD layout.
/// </summary>
public readonly record struct Vector2Int
{
    /// <summary>Creates a vector from its components.</summary>
    /// <param name="x">The X component.</param>
    /// <param name="y">The Y component.</param>
    public Vector2Int(int x, int y)
    {
        X = x;
        Y = y;
    }

    /// <summary>Creates a vector with both components set to the same value.</summary>
    /// <param name="value">The value for X and Y.</param>
    public Vector2Int(int value)
        : this(value, value) { }

    /// <summary>The X component.</summary>
    public int X { get; init; }

    /// <summary>The Y component.</summary>
    public int Y { get; init; }

    /// <summary>Gets the vector (0, 0).</summary>
    public static Vector2Int Zero => new(0, 0);

    /// <summary>Gets the vector (1, 1).</summary>
    public static Vector2Int One => new(1, 1);

    /// <summary>Gets the vector (1, 0).</summary>
    public static Vector2Int UnitX => new(1, 0);

    /// <summary>Gets the vector (0, 1).</summary>
    public static Vector2Int UnitY => new(0, 1);

    /// <inheritdoc/>
    public override string ToString() => $"({X}, {Y})";

    /// <summary>Adds two vectors component-wise.</summary>
    public static Vector2Int operator +(Vector2Int left, Vector2Int right) =>
        new(left.X + right.X, left.Y + right.Y);

    /// <summary>Subtracts two vectors component-wise.</summary>
    public static Vector2Int operator -(Vector2Int left, Vector2Int right) =>
        new(left.X - right.X, left.Y - right.Y);

    /// <summary>Returns the vector unchanged.</summary>
    public static Vector2Int operator +(Vector2Int value) => value;

    /// <summary>Negates both components.</summary>
    public static Vector2Int operator -(Vector2Int value) => new(-value.X, -value.Y);

    /// <summary>Multiplies both components by a scalar.</summary>
    public static Vector2Int operator *(Vector2Int value, int scalar) =>
        new(value.X * scalar, value.Y * scalar);

    /// <summary>Multiplies both components by a scalar.</summary>
    public static Vector2Int operator *(int scalar, Vector2Int value) => value * scalar;

    /// <summary>Multiplies two vectors component-wise.</summary>
    public static Vector2Int operator *(Vector2Int left, Vector2Int right) =>
        new(left.X * right.X, left.Y * right.Y);

    /// <summary>Divides both components by a scalar, truncating toward zero.</summary>
    public static Vector2Int operator /(Vector2Int value, int scalar) =>
        new(value.X / scalar, value.Y / scalar);

    /// <summary>Divides two vectors component-wise, truncating toward zero.</summary>
    public static Vector2Int operator /(Vector2Int left, Vector2Int right) =>
        new(left.X / right.X, left.Y / right.Y);

    /// <summary>Returns the component-wise minimum of two vectors.</summary>
    public static Vector2Int Min(Vector2Int left, Vector2Int right) =>
        new(Math.Min(left.X, right.X), Math.Min(left.Y, right.Y));

    /// <summary>Returns the component-wise maximum of two vectors.</summary>
    public static Vector2Int Max(Vector2Int left, Vector2Int right) =>
        new(Math.Max(left.X, right.X), Math.Max(left.Y, right.Y));

    /// <summary>Clamps each component of <paramref name="value"/> to the range [min, max].</summary>
    public static Vector2Int Clamp(Vector2Int value, Vector2Int min, Vector2Int max) =>
        new(Math.Clamp(value.X, min.X, max.X), Math.Clamp(value.Y, min.Y, max.Y));

    /// <summary>Returns the component-wise absolute value; <see cref="int.MinValue"/> wraps to itself.</summary>
    public static Vector2Int Abs(Vector2Int value) =>
        new(value.X < 0 ? -value.X : value.X, value.Y < 0 ? -value.Y : value.Y);

    /// <summary>Returns the dot product, computed in 64-bit to avoid intermediate overflow.</summary>
    public static long Dot(Vector2Int left, Vector2Int right) =>
        ((long)left.X * right.X) + ((long)left.Y * right.Y);

    /// <summary>Returns the squared length, computed in 64-bit with no floating point.</summary>
    public readonly long LengthSquared() => Dot(this, this);

    /// <summary>Converts to <see cref="System.Numerics.Vector2"/> for float-based engine math.</summary>
    public static implicit operator System.Numerics.Vector2(Vector2Int value) => new(value.X, value.Y);
}

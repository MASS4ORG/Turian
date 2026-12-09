namespace Turian.Engine.Core;

/// <summary>
/// A three-component 16-bit integer vector for compact voxel and sprite-sheet coordinates, shaped like
/// <see cref="System.Numerics.Vector3"/>. Arithmetic wraps on overflow, as default C# short math does.
/// </summary>
public readonly record struct Vector3Short
{
    /// <summary>Creates a vector from its components.</summary>
    /// <param name="x">The X component.</param>
    /// <param name="y">The Y component.</param>
    /// <param name="z">The Z component.</param>
    public Vector3Short(short x, short y, short z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    /// <summary>Creates a vector with all components set to the same value.</summary>
    /// <param name="value">The value for X, Y and Z.</param>
    public Vector3Short(short value)
        : this(value, value, value) { }

    /// <summary>Creates a vector from a two-component vector and a Z component.</summary>
    /// <param name="xy">The X and Y components.</param>
    /// <param name="z">The Z component.</param>
    public Vector3Short(Vector2Short xy, short z)
        : this(xy.X, xy.Y, z) { }

    /// <summary>The X component.</summary>
    public short X { get; init; }

    /// <summary>The Y component.</summary>
    public short Y { get; init; }

    /// <summary>The Z component.</summary>
    public short Z { get; init; }

    /// <summary>Gets the vector (0, 0, 0).</summary>
    public static Vector3Short Zero => new(0, 0, 0);

    /// <summary>Gets the vector (1, 1, 1).</summary>
    public static Vector3Short One => new(1, 1, 1);

    /// <summary>Gets the vector (1, 0, 0).</summary>
    public static Vector3Short UnitX => new(1, 0, 0);

    /// <summary>Gets the vector (0, 1, 0).</summary>
    public static Vector3Short UnitY => new(0, 1, 0);

    /// <summary>Gets the vector (0, 0, 1).</summary>
    public static Vector3Short UnitZ => new(0, 0, 1);

    /// <inheritdoc/>
    public override string ToString() => $"({X}, {Y}, {Z})";

    /// <summary>Adds two vectors component-wise, wrapping on overflow.</summary>
    public static Vector3Short operator +(Vector3Short left, Vector3Short right) =>
        new((short)(left.X + right.X), (short)(left.Y + right.Y), (short)(left.Z + right.Z));

    /// <summary>Subtracts two vectors component-wise, wrapping on overflow.</summary>
    public static Vector3Short operator -(Vector3Short left, Vector3Short right) =>
        new((short)(left.X - right.X), (short)(left.Y - right.Y), (short)(left.Z - right.Z));

    /// <summary>Returns the vector unchanged.</summary>
    public static Vector3Short operator +(Vector3Short value) => value;

    /// <summary>Negates all components, wrapping on overflow.</summary>
    public static Vector3Short operator -(Vector3Short value) =>
        new((short)-value.X, (short)-value.Y, (short)-value.Z);

    /// <summary>Multiplies all components by a scalar, wrapping on overflow.</summary>
    public static Vector3Short operator *(Vector3Short value, short scalar) =>
        new((short)(value.X * scalar), (short)(value.Y * scalar), (short)(value.Z * scalar));

    /// <summary>Multiplies all components by a scalar, wrapping on overflow.</summary>
    public static Vector3Short operator *(short scalar, Vector3Short value) => value * scalar;

    /// <summary>Multiplies two vectors component-wise, wrapping on overflow.</summary>
    public static Vector3Short operator *(Vector3Short left, Vector3Short right) =>
        new((short)(left.X * right.X), (short)(left.Y * right.Y), (short)(left.Z * right.Z));

    /// <summary>Divides all components by a scalar, truncating toward zero.</summary>
    public static Vector3Short operator /(Vector3Short value, short scalar) =>
        new((short)(value.X / scalar), (short)(value.Y / scalar), (short)(value.Z / scalar));

    /// <summary>Divides two vectors component-wise, truncating toward zero.</summary>
    public static Vector3Short operator /(Vector3Short left, Vector3Short right) =>
        new((short)(left.X / right.X), (short)(left.Y / right.Y), (short)(left.Z / right.Z));

    /// <summary>Returns the component-wise minimum of two vectors.</summary>
    public static Vector3Short Min(Vector3Short left, Vector3Short right) =>
        new(Math.Min(left.X, right.X), Math.Min(left.Y, right.Y), Math.Min(left.Z, right.Z));

    /// <summary>Returns the component-wise maximum of two vectors.</summary>
    public static Vector3Short Max(Vector3Short left, Vector3Short right) =>
        new(Math.Max(left.X, right.X), Math.Max(left.Y, right.Y), Math.Max(left.Z, right.Z));

    /// <summary>Clamps each component of <paramref name="value"/> to the range [min, max].</summary>
    public static Vector3Short Clamp(Vector3Short value, Vector3Short min, Vector3Short max) =>
        new(Math.Clamp(value.X, min.X, max.X), Math.Clamp(value.Y, min.Y, max.Y), Math.Clamp(value.Z, min.Z, max.Z));

    /// <summary>Returns the component-wise absolute value; <see cref="short.MinValue"/> wraps to itself.</summary>
    public static Vector3Short Abs(Vector3Short value) =>
        new(
            (short)(value.X < 0 ? -value.X : value.X),
            (short)(value.Y < 0 ? -value.Y : value.Y),
            (short)(value.Z < 0 ? -value.Z : value.Z)
        );

    /// <summary>Returns the dot product in 64-bit, since two products of shorts can exceed <see cref="int"/>.</summary>
    public static long Dot(Vector3Short left, Vector3Short right) =>
        ((long)left.X * right.X) + ((long)left.Y * right.Y) + ((long)left.Z * right.Z);

    /// <summary>Returns the cross product; each component wraps to 16 bits on overflow.</summary>
    public static Vector3Short Cross(Vector3Short left, Vector3Short right) =>
        new(
            (short)((left.Y * right.Z) - (left.Z * right.Y)),
            (short)((left.Z * right.X) - (left.X * right.Z)),
            (short)((left.X * right.Y) - (left.Y * right.X))
        );

    /// <summary>Returns the squared length in 64-bit with no floating point.</summary>
    public readonly long LengthSquared() => Dot(this, this);

    /// <summary>Widens to <see cref="Vector3Int"/>; this never loses data.</summary>
    public static implicit operator Vector3Int(Vector3Short value) => new(value.X, value.Y, value.Z);

    /// <summary>Narrows to <see cref="Vector3Short"/>; components outside the short range wrap.</summary>
    public static explicit operator Vector3Short(Vector3Int value) =>
        new((short)value.X, (short)value.Y, (short)value.Z);
}

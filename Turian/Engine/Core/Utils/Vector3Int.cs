namespace Turian.Engine.Core;

/// <summary>
/// A three-component integer vector for voxel cells, grid offsets and counts, shaped like
/// <see cref="System.Numerics.Vector3"/> but without its single-precision SIMD layout.
/// </summary>
public readonly record struct Vector3Int
{
    /// <summary>Creates a vector from its components.</summary>
    /// <param name="x">The X component.</param>
    /// <param name="y">The Y component.</param>
    /// <param name="z">The Z component.</param>
    public Vector3Int(int x, int y, int z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    /// <summary>Creates a vector with all components set to the same value.</summary>
    /// <param name="value">The value for X, Y and Z.</param>
    public Vector3Int(int value)
        : this(value, value, value) { }

    /// <summary>Creates a vector from a two-component vector and a Z component.</summary>
    /// <param name="xy">The X and Y components.</param>
    /// <param name="z">The Z component.</param>
    public Vector3Int(Vector2Int xy, int z)
        : this(xy.X, xy.Y, z) { }

    /// <summary>The X component.</summary>
    public int X { get; init; }

    /// <summary>The Y component.</summary>
    public int Y { get; init; }

    /// <summary>The Z component.</summary>
    public int Z { get; init; }

    /// <summary>Gets the vector (0, 0, 0).</summary>
    public static Vector3Int Zero => new(0, 0, 0);

    /// <summary>Gets the vector (1, 1, 1).</summary>
    public static Vector3Int One => new(1, 1, 1);

    /// <summary>Gets the vector (1, 0, 0).</summary>
    public static Vector3Int UnitX => new(1, 0, 0);

    /// <summary>Gets the vector (0, 1, 0).</summary>
    public static Vector3Int UnitY => new(0, 1, 0);

    /// <summary>Gets the vector (0, 0, 1).</summary>
    public static Vector3Int UnitZ => new(0, 0, 1);

    /// <inheritdoc/>
    public override string ToString() => $"({X}, {Y}, {Z})";

    /// <summary>Adds two vectors component-wise.</summary>
    public static Vector3Int operator +(Vector3Int left, Vector3Int right) =>
        new(left.X + right.X, left.Y + right.Y, left.Z + right.Z);

    /// <summary>Subtracts two vectors component-wise.</summary>
    public static Vector3Int operator -(Vector3Int left, Vector3Int right) =>
        new(left.X - right.X, left.Y - right.Y, left.Z - right.Z);

    /// <summary>Returns the vector unchanged.</summary>
    public static Vector3Int operator +(Vector3Int value) => value;

    /// <summary>Negates all components.</summary>
    public static Vector3Int operator -(Vector3Int value) => new(-value.X, -value.Y, -value.Z);

    /// <summary>Multiplies all components by a scalar.</summary>
    public static Vector3Int operator *(Vector3Int value, int scalar) =>
        new(value.X * scalar, value.Y * scalar, value.Z * scalar);

    /// <summary>Multiplies all components by a scalar.</summary>
    public static Vector3Int operator *(int scalar, Vector3Int value) => value * scalar;

    /// <summary>Multiplies two vectors component-wise.</summary>
    public static Vector3Int operator *(Vector3Int left, Vector3Int right) =>
        new(left.X * right.X, left.Y * right.Y, left.Z * right.Z);

    /// <summary>Divides all components by a scalar, truncating toward zero.</summary>
    public static Vector3Int operator /(Vector3Int value, int scalar) =>
        new(value.X / scalar, value.Y / scalar, value.Z / scalar);

    /// <summary>Divides two vectors component-wise, truncating toward zero.</summary>
    public static Vector3Int operator /(Vector3Int left, Vector3Int right) =>
        new(left.X / right.X, left.Y / right.Y, left.Z / right.Z);

    /// <summary>Returns the component-wise minimum of two vectors.</summary>
    public static Vector3Int Min(Vector3Int left, Vector3Int right) =>
        new(Math.Min(left.X, right.X), Math.Min(left.Y, right.Y), Math.Min(left.Z, right.Z));

    /// <summary>Returns the component-wise maximum of two vectors.</summary>
    public static Vector3Int Max(Vector3Int left, Vector3Int right) =>
        new(Math.Max(left.X, right.X), Math.Max(left.Y, right.Y), Math.Max(left.Z, right.Z));

    /// <summary>Clamps each component of <paramref name="value"/> to the range [min, max].</summary>
    public static Vector3Int Clamp(Vector3Int value, Vector3Int min, Vector3Int max) =>
        new(Math.Clamp(value.X, min.X, max.X), Math.Clamp(value.Y, min.Y, max.Y), Math.Clamp(value.Z, min.Z, max.Z));

    /// <summary>Returns the component-wise absolute value; <see cref="int.MinValue"/> wraps to itself.</summary>
    public static Vector3Int Abs(Vector3Int value) =>
        new(value.X < 0 ? -value.X : value.X, value.Y < 0 ? -value.Y : value.Y, value.Z < 0 ? -value.Z : value.Z);

    /// <summary>Returns the dot product, computed in 64-bit to avoid intermediate overflow.</summary>
    public static long Dot(Vector3Int left, Vector3Int right) =>
        ((long)left.X * right.X) + ((long)left.Y * right.Y) + ((long)left.Z * right.Z);

    /// <summary>Returns the cross product; its 32-bit components wrap on overflow, as default C# int math does.</summary>
    public static Vector3Int Cross(Vector3Int left, Vector3Int right) =>
        new(
            (left.Y * right.Z) - (left.Z * right.Y),
            (left.Z * right.X) - (left.X * right.Z),
            (left.X * right.Y) - (left.Y * right.X)
        );

    /// <summary>Returns the squared length, computed in 64-bit with no floating point.</summary>
    public readonly long LengthSquared() => Dot(this, this);

    /// <summary>Converts to <see cref="System.Numerics.Vector3"/> for float-based engine math.</summary>
    public static implicit operator System.Numerics.Vector3(Vector3Int value) => new(value.X, value.Y, value.Z);
}

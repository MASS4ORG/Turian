namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws <see cref="Vector2Int"/>, <see cref="Vector2Short"/>, <see cref="Vector3Int"/> and <see cref="Vector3Short"/>
/// as one labelled row of X, Y and optional Z fields. Each edited axis is rounded and clamped to its component type,
/// so scrubbing never wraps or throws.
/// </summary>
[CustomEditor(typeof(Vector2Int))]
[CustomEditor(typeof(Vector2Short))]
[CustomEditor(typeof(Vector3Int))]
[CustomEditor(typeof(Vector3Short))]
sealed class IntVectorDrawer : IPropertyDrawer
{
    /// <inheritdoc />
    public void Draw(Gui gui, FormField field, string id, FormRenderContext context) =>
        FormControls.Row(gui, field.Label, id, () => DrawValue(gui, field, id, context),
            context.IsModified?.Invoke(field) == true);

    /// <inheritdoc />
    public bool DrawValue(Gui gui, FormField field, string id, FormRenderContext context)
    {
        var parts = Split(field.GetValue());
        for (var i = 0; i < parts.Length; i++)
        {
            var axis = i;
            var part = field.Project<object, double>(field.Label, value => Split(value)[axis], (value, updated) =>
            {
                var own = Split(value);
                own[axis] = updated;
                return Compose(field.ValueType, own);
            });
            if (FormControls.AxisField(gui, i, parts[i], $"{id}/a{i}", out var next, part.HasMixedValue))
            {
                _ = part.SetValue(next);
            }
        }

        return true;
    }

    /// <summary>The components of a supported vector as doubles, or none for any other value.</summary>
    /// <param name="value">The boxed value.</param>
    /// <returns>The X, Y and, for three-component vectors, Z components, or an empty array.</returns>
    internal static double[] Split(object? value) => value switch
    {
        Vector2Int v => [v.X, v.Y],
        Vector2Short v => [v.X, v.Y],
        Vector3Int v => [v.X, v.Y, v.Z],
        Vector3Short v => [v.X, v.Y, v.Z],
        _ => [],
    };

    /// <summary>Composes a vector of <paramref name="type"/>, rounding and clamping each component to its range.</summary>
    /// <param name="type">The vector type, one of the four supported integer vectors.</param>
    /// <param name="parts">The X, Y and, for three-component vectors, Z components.</param>
    /// <returns>The boxed vector.</returns>
    internal static object Compose(Type type, double[] parts)
    {
        if (type == typeof(Vector2Short))
        {
            return new Vector2Short(ToShort(parts[0]), ToShort(parts[1]));
        }

        if (type == typeof(Vector3Short))
        {
            return new Vector3Short(ToShort(parts[0]), ToShort(parts[1]), ToShort(parts[2]));
        }

        if (type == typeof(Vector3Int))
        {
            return new Vector3Int(ToInt(parts[0]), ToInt(parts[1]), ToInt(parts[2]));
        }

        return new Vector2Int(ToInt(parts[0]), ToInt(parts[1]));
    }

    /// <summary>Rounds and clamps a component to the 16-bit range.</summary>
    /// <param name="value">The edited component.</param>
    /// <returns>The short component.</returns>
    static short ToShort(double value) => (short)Snap(value, short.MinValue, short.MaxValue);

    /// <summary>Rounds and clamps a component to the 32-bit range.</summary>
    /// <param name="value">The edited component.</param>
    /// <returns>The int component.</returns>
    static int ToInt(double value) => (int)Snap(value, int.MinValue, int.MaxValue);

    /// <summary>Rounds an edited component to the nearest whole number inside [min, max]; NaN reads as zero.</summary>
    /// <param name="value">The edited component.</param>
    /// <param name="min">The smallest representable component.</param>
    /// <param name="max">The largest representable component.</param>
    /// <returns>The whole number, clamped to the range.</returns>
    internal static double Snap(double value, double min, double max) =>
        double.IsNaN(value) ? 0 : Math.Clamp(Math.Round(value), min, max);
}

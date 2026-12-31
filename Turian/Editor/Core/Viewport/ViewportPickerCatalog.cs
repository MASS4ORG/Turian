namespace Turian.Editor.Core;

/// <summary>The pickers editor bricks add while they are active. It is used on the UI thread.</summary>
[InternalService(InternalServiceLifetime.Singleton)]
public sealed class ViewportPickerCatalog
{
    readonly List<IViewportPicker> pickers = [];

    /// <summary>Adds a picker, such as one a brick contributes while it is active.</summary>
    /// <param name="picker">The picker.</param>
    /// <returns>The registration; disposing it removes the picker.</returns>
    public IDisposable Add(IViewportPicker picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        pickers.Add(picker);
        return new ContributionLifetime(() => pickers.Remove(picker));
    }

    /// <summary>Offers a click to the pickers in registration order until one handles it.</summary>
    /// <param name="pick">The click.</param>
    /// <returns>True when a picker handled the click; a picker that throws counts as not handling it.</returns>
    public bool TryPick(in ViewportPick pick)
    {
        foreach (var picker in pickers.ToArray())
        {
            try
            {
                if (picker.TryPick(pick))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Logger.LogDebug(ex, "A viewport picker {Picker} failed", picker.GetType().Name);
            }
        }

        return false;
    }

    /// <summary>Every picker's geometry hits along a ray; a picker that throws contributes none.</summary>
    /// <param name="root">Root of the hierarchy drawn in the Scene view.</param>
    /// <param name="ray">The world-space ray with a normalized direction.</param>
    public IReadOnlyList<(Node Node, float Distance)> Raycast(Node root, Ray ray) =>
        [.. pickers.ToArray().SelectMany(picker => Guarded<(Node, float)[]>(picker, p => [.. p.Raycast(root, ray)], []))];

    /// <summary>The union of every picker's bounds for a node.</summary>
    /// <param name="node">The node to measure.</param>
    public Bounds BoundsOf(Node node) => pickers.ToArray().Aggregate(Bounds.Empty,
        (union, picker) => union.Encapsulate(Guarded(picker, p => p.BoundsOf(node), Bounds.Empty)));

    static T Guarded<T>(IViewportPicker picker, Func<IViewportPicker, T> read, T otherwise)
    {
        try
        {
            return read(picker);
        }
        catch (Exception ex)
        {
            Log.Logger.LogDebug(ex, "A viewport picker {Picker} failed", picker.GetType().Name);
            return otherwise;
        }
    }
}

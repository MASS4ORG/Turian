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
}

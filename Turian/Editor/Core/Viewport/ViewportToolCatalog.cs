namespace Turian.Editor.Core;

/// <summary>The viewport tools editor bricks add. It is used on the UI thread.</summary>
[InternalService(InternalServiceLifetime.Singleton)]
public sealed class ViewportToolCatalog
{
    readonly List<IViewportTool> tools = [];

    /// <summary>The first active tool in registration order, or null when none is active.</summary>
    public IViewportTool? ActiveTool => tools.ToArray().FirstOrDefault(IsActive);

    /// <summary>Adds a tool.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>The registration; disposing it removes the tool.</returns>
    public IDisposable Add(IViewportTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        tools.Add(tool);
        return new ContributionLifetime(() => tools.Remove(tool));
    }

    /// <summary>Gives every tool its frame; one that throws is skipped.</summary>
    public void Update()
    {
        foreach (var tool in tools.ToArray())
        {
            try
            {
                tool.Update();
            }
            catch (Exception ex)
            {
                Log.Logger.LogDebug(ex, "A viewport tool {Tool} failed to update", tool.GetType().Name);
            }
        }
    }

    /// <summary>Whether a tool is still registered and active.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>False for a removed or inactive tool, or one that throws when asked.</returns>
    public bool IsUsable(IViewportTool tool) => tools.Contains(tool) && IsActive(tool);

    static bool IsActive(IViewportTool tool)
    {
        try
        {
            return tool.IsActive;
        }
        catch (Exception ex)
        {
            Log.Logger.LogDebug(ex, "A viewport tool {Tool} failed", tool.GetType().Name);
            return false;
        }
    }
}

namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws a chrome item only while a Turian project is open; a plain folder has nothing to play or compile.
/// </summary>
/// <param name="project">Whether a project is open.</param>
/// <param name="item">The item.</param>
sealed class ProjectOnlyChrome(SettingsService project, IChromeItem item) : IChromeItem
{
    /// <inheritdoc />
    public void Render(Gui gui)
    {
        if (project.HasSettings)
        {
            item.Render(gui);
        }
    }
}

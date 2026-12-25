namespace Gaya.Host;

/// <summary>
/// The default <see cref="IFileDialogService"/>: one file dialog in the workbench overlay, shared by every caller
/// because the dialog is modal. An application with its own dialog registers that service instead.
/// </summary>
/// <param name="localization">Translates the place names the dialog lists; null keeps English.</param>
public sealed class FileDialogService(IShellLocalization? localization = null) : IFileDialogService, IChromeItem
{
    const float DialogWidth = 840f;
    const float DialogHeight = 460f;

    readonly FileDialogState state = new();

    /// <inheritdoc />
    public void Show(FileDialogRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        state.Open(request with
        {
            Places = request.Places ?? FilePlaces.ForThisSystem(localization),
            StartPath = request.StartPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        });
    }

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var theme = ThemeTokens.Current;
        gui.FileDialog(state).Width(theme.Scale(DialogWidth)).Height(theme.Scale(DialogHeight));
    }
}

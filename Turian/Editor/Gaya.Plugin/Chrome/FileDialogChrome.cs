namespace Gaya.Plugin.Turian;

/// <summary>
/// Hosts the studio's one file dialog in the workbench overlay slot.
/// </summary>
/// <remarks>
/// A single instance, shared by every caller, because the dialog is modal: raising a second one while
/// the first is up would strand its request. Callers hear the answer through
/// <see cref="FileDialogRequest.OnComplete"/>, which runs mid-render, so whatever it does must be safe
/// to do while the frame is being built — opening a project is, since the project switcher already
/// does exactly that.
/// </remarks>
sealed class FileDialogChrome(StudioLocalization? localization = null) : IChromeItem, IEditorSaveDialog
{
    const float dialogWidth = 840f;
    const float dialogHeight = 460f;

    readonly StudioLocalization text = localization ?? new StudioLocalization();
    readonly FileDialogState state = new();

    /// <summary>Translates the words callers put in a request, such as the names of its file filters.</summary>
    internal StudioLocalization Text => text;

    /// <summary>Raises the dialog. Called from the commands that need a path.</summary>
    /// <param name="request">What to ask the user for.</param>
    public void Show(FileDialogRequest request) => state.Open(request with
    {
        Places = request.Places ?? StudioFilePlaces.ForThisSystem(text),
        StartPath = request.StartPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    });

    /// <inheritdoc />
    public void SaveNewFile(string title, string? directory, string suggestedName, Action<string?> completed) =>
        Show(new FileDialogRequest
        {
            Mode = FileDialogMode.SaveFile,
            Title = title,
            StartPath = directory,
            InitialName = suggestedName,
            Validate = path => File.Exists(path) ? text.T("Choose a new filename.") : null,
            OnComplete = completed,
        });

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var theme = ThemeTokens.Current;
        gui.FileDialog(state).Width(theme.Scale(dialogWidth)).Height(theme.Scale(dialogHeight));
    }
}

namespace Gaya.Sdk;

/// <summary>
/// The application's one modal file dialog. Whoever needs a path raises it here, so two dialogs never compete for the
/// same overlay.
/// </summary>
public interface IFileDialogService
{
    /// <summary>Raises the dialog; the answer reaches <see cref="FileDialogRequest.OnComplete"/> or its sibling.</summary>
    /// <param name="request">What to ask the user for.</param>
    void Show(FileDialogRequest request);
}

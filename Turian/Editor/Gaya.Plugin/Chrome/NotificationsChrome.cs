namespace Gaya.Plugin.Turian;

/// <summary>
/// Shows editor notifications as toasts. Core words them in English, so the fixed sentences and the preferences path
/// are translated here; a message that carries a runtime detail, such as an exception text, stays as authored.
/// </summary>
/// <param name="notifications">The queue the editor posts to.</param>
/// <param name="localization">Translates the toasts; null means English.</param>
sealed class NotificationsChrome(EditorNotifications notifications, StudioLocalization? localization = null) : IChromeItem
{
    static readonly ToastOptions Options = new() { Duration = 7f, MaxWidth = 480f };

    readonly StudioLocalization text = localization ?? new StudioLocalization();

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        while (notifications.TryTake(out var notification))
        {
            gui.Toast(Text(notification, text), Options);
        }
    }

    /// <summary>The toast text: the message and, when there is one, where in the preferences to fix it.</summary>
    /// <param name="notification">The notification to show.</param>
    /// <param name="localization">Translates the text; null means English.</param>
    /// <returns>The text.</returns>
    public static string Text(EditorNotification notification, StudioLocalization? localization = null)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (localization is null)
        {
            return notification.SettingsPath is { } english ? $"{notification.Message} ({english})" : notification.Message;
        }

        var message = localization.T(notification.Message);
        return notification.SettingsPath is { } path
            ? localization.T("{0} ({1})", message, string.Join('/', path.Split('/').Select(segment => localization.T(segment))))
            : message;
    }
}

namespace Gaya.Sdk;

/// <summary>Tells the user about something that happened, in a toast over the window; safe to call from any thread.</summary>
public interface INotifications
{
    /// <summary>Shows a message until it was up long enough to read or the user clicks it.</summary>
    /// <param name="message">The message in the user's language; longer text wraps.</param>
    /// <param name="kind">What it is about; warnings and errors stay longer.</param>
    void Show(string message, StatusKind kind = StatusKind.Info);
}

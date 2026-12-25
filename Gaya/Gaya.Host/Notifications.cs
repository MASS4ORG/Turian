using System.Collections.Concurrent;

namespace Gaya.Host;

/// <summary>Queues messages from any thread and shows them as toasts, which the workbench draws over its panels.</summary>
public sealed class Notifications : INotifications
{
    const int LongestMessage = 600;

    readonly ConcurrentQueue<(string Message, StatusKind Kind)> pending = new();

    /// <inheritdoc />
    public void Show(string message, StatusKind kind = StatusKind.Info)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        var text = message.Trim();
        pending.Enqueue((text.Length > LongestMessage ? $"{text[..LongestMessage]}…" : text, kind));
    }

    /// <summary>Draws the toasts; call once in each pass, after everything they show above.</summary>
    /// <param name="gui">The GUI.</param>
    public void Draw(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        // Queued in the build pass only, so that both passes of a frame draw the same toasts.
        while (gui.Pass == Pass.Pass1Build && pending.TryDequeue(out var next))
        {
            gui.Toast(next.Message, OptionsFor(next.Kind));
        }

        gui.Toasts();
    }

    static ToastOptions OptionsFor(StatusKind kind)
    {
        var theme = ThemeTokens.Current;
        return new ToastOptions
        {
            Duration = kind is StatusKind.Error or StatusKind.Warning ? 20f : 7f,
            MaxWidth = theme.Scale(480f),
            Padding = theme.Scale(12f),
            Margin = theme.Scale(16f),
            FontSize = theme.Text(theme.FontSize),
            Classes = [kind switch
            {
                StatusKind.Error => "negative",
                StatusKind.Warning => "warning",
                StatusKind.Success => "positive",
                _ => "info",
            }],
        };
    }
}

using System.Globalization;

namespace Gaya.Terminal;

/// <summary>The terminals under a toolbar with one tab each. Links open as they do in the Tasks panel.</summary>
sealed partial class TerminalPanel : IPanel
{
    public const string PanelId = TerminalService.PanelId;

    readonly TerminalService _service;
    readonly ISourceOpener? _opener;
    readonly ILogger _logger;
    readonly IShellLocalization? _localization;
    readonly INotifications? _notifications;
    readonly Func<string, bool> _openExternal;
    TerminalTab? _shown;
    ThemeTokens? _theme;
    Task<bool>? _opening;
    ulong? _frame;
    string? _project;

    public TerminalPanel(TerminalService service, ISourceOpener? opener, ILogger logger,
        IShellLocalization? localization = null, INotifications? notifications = null,
        IShortcutService? shortcuts = null, Func<string, bool>? openExternal = null)
    {
        (_service, _opener, _logger) = (service, opener, logger);
        (_localization, _notifications) = (localization, notifications);
        _openExternal = openExternal ?? ShellOpen.TryOpen;
        View = new TerminalView(service, Open, shortcuts, T);
    }

    public TerminalView View { get; }

    static ThemeTokens Theme => ThemeTokens.Current;

    string T(string source) => _localization?.T(source) ?? source;

    public void Render(Gui gui)
    {
        // Both passes draw what the first one saw.
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(gui);
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            Toolbar(gui);
            View.Render(gui, _shown);
        }
    }

    void Prepare(Gui gui)
    {
        _service.Wake = gui.RequestFrame;
        if (!ReferenceEquals(_theme, ThemeTokens.Current))
        {
            _theme = ThemeTokens.Current;
            _service.SetColors(TerminalTheme.Colors());
        }

        _service.Reap();
        var shownNow = _frame is not { } last || gui.Time.Frames > last + 1 || _project != _service.Project;
        (_frame, _project) = (gui.Time.Frames, _service.Project);
        if (shownNow && _service.Tabs.Count == 0)
        {
            _ = _service.OpenShell();
        }

        _shown = _service.Active;
        _shown?.Refresh();
        CompleteOpen();
    }

    void Open(Gui gui, ConsoleLink link)
    {
        if (link.IsUrl || Directory.Exists(link.Target))
        {
            if (!_openExternal(link.Target))
            {
                Report(string.Format(CultureInfo.CurrentCulture, T(L("{0} could not be opened.")), link.Target));
            }
        }
        else if (_opener is not null && _opening is not { IsCompleted: false })
        {
            _opening = _opener.OpenAsync(link.Target, Math.Max(1, link.Line), link.Column);
        }

        gui.RequestFrame();
    }

    void CompleteOpen()
    {
        if (_opening is not { IsCompleted: true } completed)
        {
            return;
        }

        _opening = null;
        try
        {
            if (!completed.GetAwaiter().GetResult())
            {
                Report(T(L("The file could not be opened.")));
            }
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Opening a location from a terminal failed");
            Report(error.Message);
        }
    }

    void Report(string message) => _notifications?.Show(message, StatusKind.Error);
}

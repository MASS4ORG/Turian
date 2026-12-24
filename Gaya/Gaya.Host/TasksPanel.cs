using System.Globalization;

namespace Gaya.Host;

/// <summary>
/// Shows the output of the task runs as it streams in, under a toolbar with one tab per run and the actions on the
/// shown one. A link in a line opens a source location through the host's source opener, a folder or address in
/// the system.
/// </summary>
/// <param name="runner">The runs to show and control.</param>
/// <param name="opener">Opens a source location; null leaves file links without effect.</param>
/// <param name="logger">Where a failed open is reported.</param>
/// <param name="localization">Translates the panel's text; null leaves it in English.</param>
/// <param name="commands">Runs the Run Task command; null disables its button.</param>
/// <param name="notifications">Tells the user about a failed open; null shows it in the toolbar.</param>
/// <param name="openExternal">Opens a folder or address; <see cref="ShellOpen.TryOpen"/> when null.</param>
public sealed partial class TasksPanel(TaskRunner runner, ISourceOpener? opener, ILogger logger,
    IShellLocalization? localization = null, ICommandDispatcher? commands = null,
    INotifications? notifications = null, Func<string, bool>? openExternal = null) : IPanel
{
    /// <summary>The panel's id in the dock layout and the View menu.</summary>
    public const string PanelId = TaskCommands.PanelId;

    const string LogId = PanelId + "/log";

    readonly ConsoleView view = new() { CopyNeedsShift = true };
    IReadOnlyList<TaskRun> runs = [];
    TaskRun? shown;
    IReadOnlyList<TaskOutputLine> output = [];
    ConsoleLine[] lines = [];
    long firstLineNumber;
    Task<bool>? opening;
    string? openError;

    // The run whose tab icon is under the pointer; a change shows in the next frame, so that both passes agree.
    string? hotTab;
    string? nextHotTab;

    static ThemeTokens Theme => ThemeTokens.Current;

    /// <summary>The grid the output was last drawn in, to place things over a column of it.</summary>
    public ConsoleMetrics Metrics => view.Metrics;

    string T(string source) => localization?.T(source) ?? source;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        // Both passes draw what the first one saw.
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare();
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            Toolbar(gui);
            if (shown is not null && view.Render(gui, LogId, lines, Theme.Text(12f), Ink, firstLineNumber) is { } link)
            {
                Open(link);
            }
        }

        if (shown is { IsRunning: true })
        {
            gui.RequestFrame();
        }
    }

    void Prepare()
    {
        var current = runner.Current;
        (runs, hotTab) = (runner.Runs, nextHotTab);
        if (!ReferenceEquals(current, shown))
        {
            shown = current;
            openError = null;
            view.Reset();
        }

        view.Translate = T;
        var latest = shown?.Lines(out firstLineNumber) ?? [];
        if (!ReferenceEquals(latest, output))
        {
            output = latest;
            lines = [.. latest.Select(static line => line.Line)];
        }

        CompleteOpen();
    }

    Color Ink(int index) => output[index] switch
    {
        { Severity: StatusKind.Error } => Theme.LogError,
        { Severity: StatusKind.Warning } => Theme.LogWarning,
        { IsError: true } => Theme.LogError,
        _ => Theme.Ink,
    };

    void Open(ConsoleLink link)
    {
        openError = null;
        if (link.IsUrl || Directory.Exists(link.Target))
        {
            OpenOutside(link.Target);
        }
        else if (opener is not null && opening is not { IsCompleted: false })
        {
            opening = opener.OpenAsync(link.Target, Math.Max(1, link.Line), link.Column);
        }
    }

    void OpenOutside(string target)
    {
        if (!(openExternal ?? ShellOpen.TryOpen)(target))
        {
            Report(string.Format(CultureInfo.CurrentCulture, T(L("{0} could not be opened.")), target));
        }
    }

    void CompleteOpen()
    {
        if (opening is not { IsCompleted: true } completed)
        {
            return;
        }

        opening = null;
        try
        {
            if (!completed.GetAwaiter().GetResult())
            {
                Report(T(L("The file could not be opened.")));
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Opening a location from the task output failed");
            Report(error.Message);
        }
    }

    void Report(string message)
    {
        if (notifications is null)
        {
            openError = message;
        }
        else
        {
            notifications.Show(message, StatusKind.Error);
        }
    }
}

using System.Text;

namespace Gaya.Terminal;

/// <summary>
/// Owns the open terminals, one per tab. Each project has its own tabs, and the ones of the other projects keep
/// running. Used from the UI thread; sessions report from their own threads and are disposed on the thread pool,
/// because ending a program may take seconds.
/// </summary>
sealed class TerminalService(
    TerminalSettings settings,
    ILogger logger,
    IWorkspaceContext? workspace = null,
    IShellHost? shell = null,
    IFocusTracker? focus = null,
    INotifications? notifications = null,
    Func<IReadOnlyList<TerminalShell>>? findShells = null,
    IShellLocalization? localization = null) : ITerminals, IDisposable
{
    public const string PanelId = "gaya.terminal";
    const int MaxClipboardBytes = 1 << 20;

    readonly List<TerminalTab> _tabs = [];
    readonly Dictionary<string, TerminalTab> _active = new(WorkspacePaths.Comparer);
    readonly List<Task> _closing = [];
    IReadOnlyList<TerminalShell>? _shells;
    int _numbers;
    bool _unavailableReported;
    bool _disposed;
    volatile bool _focused;

    /// <summary>The open project's folder, or empty when none is open.</summary>
    public string Project => Path.TrimEndingDirectorySeparator(workspace?.RootPath ?? string.Empty);

    /// <summary>The tabs of the open project.</summary>
    public IReadOnlyList<TerminalTab> Tabs => TabsOf(Project);

    /// <summary>The open project's tab in front.</summary>
    public TerminalTab? Active => _active.GetValueOrDefault(Project);

    public TerminalSettings Settings => settings;

    public IReadOnlyList<TerminalShell> Shells => _shells ??= (findShells ?? TerminalShells.Find)();

    /// <summary>Asks for a frame; safe from any thread. Set by the panel once it was drawn.</summary>
    public Action? Wake { get; set; }

    /// <summary>The grid new terminals start with, which the view keeps at its own size.</summary>
    public (int Columns, int Rows) Size { get; set; } = (80, 24);

    /// <summary>Whether the view has the keyboard.</summary>
    public bool Focused
    {
        get => _focused;
        set => _focused = value;
    }

    /// <summary>
    /// How many more frames the view asks for the keyboard; a closing menu takes it back for a frame or two.
    /// </summary>
    public int FocusFrames { get; set; }

    public void RequestFocus() => FocusFrames = 4;

    /// <summary>Whether the view was drawn since the last tick.</summary>
    public bool Drawn { get; set; }

    public void Open(ProcessLaunch? launch = null, string? title = null, string? folder = null)
    {
        var tab = launch is null
            ? OpenShell(null, title, folder)
            : Start(launch, title ?? Path.GetFileNameWithoutExtension(launch.FileName), keep: true);
        if (tab is not null)
        {
            Show();
        }
    }

    /// <summary>Shows the panel and gives the terminal the keyboard.</summary>
    public void Show()
    {
        shell?.ShowPanel(PanelId);
        focus?.Focus(PanelId);
        RequestFocus();
        Wake?.Invoke();
    }

    /// <summary>Hides the panel when the terminal has the keyboard, else shows it.</summary>
    public void Toggle()
    {
        if (Focused)
        {
            Focused = false;
            shell?.ClosePanel(PanelId);
        }
        else
        {
            Show();
        }
    }

    public TerminalTab? OpenShell(TerminalShell? chosen = null, string? title = null, string? folder = null)
    {
        chosen ??= DefaultShell();
        if (chosen is null)
        {
            var message = L("No shell was found.");
            notifications?.Show(localization?.T(message) ?? message, StatusKind.Error);
            return null;
        }

        return Start(folder is null ? chosen.Launch : chosen.Launch with { WorkingDirectory = folder },
            title ?? chosen.Name, keep: false);
    }

    TerminalShell? DefaultShell() => Shells.FirstOrDefault(found => found.Id == settings.DefaultShell)
        ?? (Shells.Count > 0 ? Shells[0] : null);

    IReadOnlyList<TerminalTab> TabsOf(string project) =>
        [.. _tabs.Where(tab => WorkspacePaths.Comparer.Equals(tab.Project, project))];

    public void Select(string key)
    {
        if (_tabs.Find(tab => tab.Key == key) is { } tab)
        {
            _active[tab.Project] = tab;
        }
    }

    public void Close(TerminalTab tab)
    {
        var index = TabsOf(tab.Project).ToList().IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        _tabs.Remove(tab);
        if (_active.GetValueOrDefault(tab.Project) == tab)
        {
            var left = TabsOf(tab.Project);
            _active.Remove(tab.Project);
            if (left.Count > 0)
            {
                _active[tab.Project] = left[Math.Min(index, left.Count - 1)];
            }
        }

        _closing.RemoveAll(static task => task.IsCompleted);
        _closing.Add(Task.Run(tab.Session.Dispose));
    }

    /// <summary>Closes the tabs of shells that ended well.</summary>
    public void Reap()
    {
        foreach (var tab in _tabs.Where(static tab => !tab.Keep && tab.Session.ExitCode == 0).ToArray())
        {
            Close(tab);
        }
    }

    public void SetColors(TerminalColors colors)
    {
        foreach (var tab in _tabs)
        {
            tab.Session.Screen.SetColors(colors);
            tab.Dirty = true;
        }
    }

    /// <summary>Ends every program and waits for it, so none outlives the studio.</summary>
    public void Dispose()
    {
        _disposed = true;
        Wake = null;
        while (_tabs.Count > 0)
        {
            Close(_tabs[0]);
        }

        if (!Task.WaitAll([.. _closing], TimeSpan.FromSeconds(10)))
        {
            logger.LogWarning("A terminal did not end in time");
        }
    }

    TerminalTab? Start(ProcessLaunch launch, string name, bool keep)
    {
        if (_disposed)
        {
            return null;
        }

        if (Launch(launch) is not { } session)
        {
            return null;
        }

        var tab = new TerminalTab(++_numbers, session, name, keep, Project);
        session.Changed += () =>
        {
            tab.Dirty = true;
            Wake?.Invoke();
        };
        session.Screen.ClipboardWriteRequested += text => OfferClipboard(tab, text);
        _tabs.Add(tab);
        _active[tab.Project] = tab;
        Wake?.Invoke();
        return tab;
    }

    // Null when the program could not start, which the user is told.
    TerminalSession? Launch(ProcessLaunch launch)
    {
        var folder = workspace?.RootPath is { } root && Directory.Exists(root)
            ? root
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            return TerminalSession.Start(
                launch with { WorkingDirectory = launch.WorkingDirectory ?? folder },
                Size.Columns, Size.Rows, Math.Clamp(settings.ScrollbackLines, 0, 100_000), TerminalTheme.Colors());
        }
        catch (TerminalUnavailableException error)
        {
            if (!_unavailableReported)
            {
                _unavailableReported = true;
                Report(error, error.Message);
            }
        }
        catch (InvalidOperationException error)
        {
            Report(error, error.Message);
        }

        return null;
    }

    // Accepted only from the terminal the user is in, at the time it asks.
    void OfferClipboard(TerminalTab tab, string text)
    {
        if (settings.AllowClipboardWrite && Focused && Active == tab
            && Encoding.UTF8.GetByteCount(text) <= MaxClipboardBytes)
        {
            Interlocked.Exchange(ref tab.PendingClipboard, text);
            Wake?.Invoke();
        }
    }

    void Report(Exception error, string message)
    {
        logger.LogError(error, "A terminal could not start");
        notifications?.Show(message, StatusKind.Error);
    }

}

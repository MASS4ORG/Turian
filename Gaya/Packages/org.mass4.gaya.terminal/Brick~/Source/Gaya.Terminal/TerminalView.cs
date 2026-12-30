using System.Numerics;

namespace Gaya.Terminal;

/// <summary>The grid of the shown terminal: it sizes the session, draws its screen and takes its input.</summary>
sealed partial class TerminalView(TerminalService service, Action<Gui, ConsoleLink> open,
    IShortcutService? shortcuts, Func<string, string> translate)
{
    public const string Id = TerminalService.PanelId + "/view";
    const double BlinkSeconds = 0.53;

    TerminalTab? _shown;
    bool _focused;
    bool _menuOpen;
    double _blinkFrom;

    static bool Mac => OperatingSystem.IsMacOS();

    /// <summary>The size of a cell in the last frame.</summary>
    public ConsoleMetrics Metrics { get; private set; }

    /// <summary>Where the grid of the last frame started.</summary>
    public Vector2 Origin { get; private set; }

    public void Render(Gui gui, TerminalTab? tab)
    {
        using (gui.Node(-1, -1, Id).Expand().Enter())
        {
            var size = Math.Clamp(service.Settings.FontSize, 6f, 48f)
                * ThemeTokens.Current.FontSize / ThemeTokens.Default.FontSize;
            var metrics = ConsoleMetrics.From(gui, size);
            if (gui.Pass == Pass.Pass2Render)
            {
                Metrics = metrics;
                Draw(gui, gui.CurrentNode, tab, metrics);
            }
        }

        gui.ContextMenu(ref _menuOpen, menu => BuildMenu(gui, menu), id: Id + "/menu");
    }

    void Draw(Gui gui, LayoutNode node, TerminalTab? tab, ConsoleMetrics metrics)
    {
        gui.Focus.RegisterFocusableControl(Id, node.Parent?.Id, true, true, node.Center);
        gui.Focus.RegisterTextInput(Id);
        gui.Focus.SetClaimsTab(Id, true);
        gui.Focus.SetClaimsArrowKeys(Id, true);
        if (service.FocusFrames > 0)
        {
            service.FocusFrames--;
            gui.RequestFocus(Id);
            gui.RequestFrame();
        }

        TrackFocus(gui, tab);
        if (tab?.Frame is not { } frame)
        {
            return;
        }

        var rect = node.Rect;
        var theme = ThemeTokens.Current;
        var padding = theme.Spacing;
        var origin = Origin = new Vector2(rect.X + padding, rect.Y);
        Resize(tab, metrics, rect.W - padding - BarWidth, rect.H);

        gui.ClipContent();
        gui.DrawRect(rect, TerminalTheme.ToColor(frame.Background));
        var hot = Mouse(gui, node, tab, frame, metrics);
        if (_focused && !_menuOpen)
        {
            Keys(gui, tab);
        }

        CopyRequested(gui, tab);
        TerminalPainter.Paint(gui, frame, origin, metrics);
        if (hot is { } under)
        {
            Underline(gui, under, metrics);
        }

        Cursor(gui, frame, metrics);
        Scrollbar(gui, node, frame, metrics);
    }

    void TrackFocus(Gui gui, TerminalTab? tab)
    {
        var focused = gui.HasFocus(Id);
        service.Focused = focused;
        service.Drawn = true;
        if (focused == _focused && tab == _shown)
        {
            return;
        }

        if (_focused)
        {
            Report(_shown, false);
        }

        if (focused)
        {
            Report(tab, true);
        }

        if (tab != _shown)
        {
            _selecting = false;
            _reported.Clear();
        }

        _shown = tab;
        _focused = focused;
        Blink(gui);

        static void Report(TerminalTab? of, bool focused)
        {
            if (of is { Session.IsRunning: true })
            {
                of.Session.Send(of.Session.Screen.EncodeFocus(focused));
            }
        }
    }

    // The only place the session's size changes.
    void Resize(TerminalTab tab, ConsoleMetrics metrics, float width, float height)
    {
        var columns = (int)(width / metrics.CellWidth);
        var rows = (int)(height / metrics.RowHeight);
        if (columns >= 2 && rows >= 1)
        {
            service.Size = (columns, rows);
            tab.Session.Resize(columns, rows, CellPixels(metrics.CellWidth), CellPixels(metrics.RowHeight));
        }
    }

    static int CellPixels(float length) => Math.Max(1, (int)MathF.Round(length));

    void Blink(Gui gui) => _blinkFrom = gui.Clock.Elapsed;

    void Cursor(Gui gui, TerminalFrame frame, ConsoleMetrics metrics)
    {
        if (_focused && service.Settings.CursorBlink && frame.Cursor.Visible)
        {
            var elapsed = gui.Clock.Elapsed - _blinkFrom;
            gui.RequestFrameIn(BlinkSeconds - elapsed % BlinkSeconds);
            if ((long)(elapsed / BlinkSeconds) % 2 == 1)
            {
                return;
            }
        }

        TerminalPainter.Cursor(gui, frame, Origin, metrics, _focused);
    }

    void CopyRequested(Gui gui, TerminalTab tab)
    {
        if (Interlocked.Exchange(ref tab.PendingClipboard, null) is { } text)
        {
            gui.Input.SetClipboardText(text);
        }
    }

    // What the program shows changed because of the user, not because of output.
    static void Changed(Gui gui, TerminalTab tab)
    {
        tab.Dirty = true;
        gui.RequestFrame();
    }

    void Copy(Gui gui, TerminalTab tab)
    {
        var text = tab.Session.Screen.SelectedText();
        if (text.Length > 0)
        {
            gui.Input.SetClipboardText(text);
        }
    }

    void Paste(Gui gui, TerminalTab tab)
    {
        var text = gui.Input.GetClipboardText();
        if (!string.IsNullOrEmpty(text))
        {
            Typing(gui, tab);
            tab.Session.Paste(text);
        }
    }

    /// <summary>Erases the history and the screen but keeps the prompt's line.</summary>
    public static void Clear(Gui? gui, TerminalTab tab)
    {
        tab.Session.Screen.Clear();
        tab.Dirty = true;
        gui?.RequestFrame();
    }

    void BuildMenu(Gui gui, ContextMenuBuilder menu)
    {
        if (_shown is not { } tab)
        {
            return;
        }

        menu.Item(translate(L("Copy")), () => Copy(gui, tab), tab.Session.Screen.HasSelection);
        menu.Item(translate(L("Paste")), () => Paste(gui, tab), tab.Session.IsRunning);
        menu.Item(translate(L("Select All")), () =>
        {
            tab.Session.Screen.SelectAll();
            Changed(gui, tab);
        });
        menu.Item(translate(L("Clear")), () => Clear(gui, tab));
        if (_menuLink is { } link)
        {
            menu.Item(translate(L("Open Link")), () => open(gui, link));
        }
    }
}

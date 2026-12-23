namespace Gaya.Terminal;

/// <summary>One tab: a session and what the panel remembers about it.</summary>
sealed class TerminalTab(int number, TerminalSession session, string name, bool keep, string project)
{
    volatile bool _dirty = true;

    public string Key { get; } = $"terminal-{number}";

    public TerminalSession Session { get; } = session;

    /// <summary>The program's title, or what the tab was opened as.</summary>
    public string Title => Session.Title.Length > 0 ? Session.Title : name;

    /// <summary>The folder of the project it was opened in.</summary>
    public string Project { get; } = project;

    /// <summary>Whether the tab stays after the program ends, whatever its exit code.</summary>
    public bool Keep { get; } = keep;

    /// <summary>Whether the screen changed since <see cref="Frame"/> was taken.</summary>
    public bool Dirty
    {
        get => _dirty;
        set => _dirty = value;
    }

    /// <summary>The screen as last drawn.</summary>
    public TerminalFrame? Frame { get; private set; }

    /// <summary>Text the program asked to put on the clipboard, until the panel does it.</summary>
    public string? PendingClipboard;

    public void Refresh()
    {
        if (Dirty || Frame is null)
        {
            Dirty = false;
            Frame = Session.Snapshot();
        }
    }
}

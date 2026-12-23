namespace Gaya.Terminal;

/// <summary>How the terminals look and behave.</summary>
[EditorSetting("Terminal", Id = PageId)]
public sealed class TerminalSettings
{
    /// <summary>The stable id of the page.</summary>
    public const string PageId = "gaya.terminal";

    /// <summary>Gets or sets the id of the shell new terminals run; empty is the system's.</summary>
    [EditorSetting("Default shell")]
    public string DefaultShell { get; set; } = "";

    /// <summary>Gets or sets the font size of the grid.</summary>
    [EditorSetting("Font size")]
    public float FontSize { get; set; } = 12f;

    /// <summary>Gets or sets how many lines of history a new terminal keeps.</summary>
    [EditorSetting("Scrollback lines", Description = "Applies to new terminals.")]
    public int ScrollbackLines { get; set; } = 10_000;

    /// <summary>Gets or sets whether the cursor blinks.</summary>
    [EditorSetting("Cursor blink")]
    public bool CursorBlink { get; set; } = true;

    /// <summary>Gets or sets whether the program in the focused terminal may set the clipboard.</summary>
    [EditorSetting("Programs may write the clipboard", Description = "Through OSC 52, in the focused terminal only.")]
    public bool AllowClipboardWrite { get; set; } = true;
}

/// <summary>The default shell as a list of the shells found, with the system's first.</summary>
sealed class ShellFieldEditor(Func<IReadOnlyList<TerminalShell>> shells, Func<string, string> translate)
    : ISettingsFieldEditor
{
    public float Rows => 1f;

    public void Draw(Gui gui, SettingsFieldContext field)
    {
        var found = shells();
        List<Content> options = [translate(L("System default")), .. found.Select(static shell => (Content)shell.Name)];
        var current = field.Value as string;
        var selected = 0;
        for (var i = 0; i < found.Count; i++)
        {
            selected = found[i].Id == current ? i + 1 : selected;
        }

        if (gui.Dropdown(options, ref selected, id: field.Id + "/shell").Changed)
        {
            field.SetValue(selected > 0 ? found[selected - 1].Id : "");
        }
    }
}

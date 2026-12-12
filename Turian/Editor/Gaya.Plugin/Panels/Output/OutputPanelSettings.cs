namespace Gaya.Plugin.Turian;

/// <summary>
/// The Output console's preferences: what it shows (timestamp, monospace, how many lines an entry
/// may occupy) and when it empties itself (before play, a standalone build or a script recompile
/// starts). Stored with the user and listed in the Settings panel; the Output panel's own settings
/// row edits the same object.
/// </summary>
[EditorSetting("Output", Id = PageId, Description = "How the Output console displays its entries and when it clears itself.")]
public sealed class OutputPanelSettings
{
    /// <summary>The settings page's id, keying the stored values and the panel's change reports.</summary>
    public const string PageId = "gaya.turian.outputPanel";

    /// <summary>Whether each entry is prefixed with the time its message arrived.</summary>
    [EditorSetting("Show Timestamp")]
    public bool ShowTimestamp { get; set; } = true;

    /// <summary>Whether entries are drawn in a monospaced font.</summary>
    [EditorSetting("Monospace")]
    public bool Monospace { get; set; }

    /// <summary>Whether messages from Studio and engine services are listed beside the project's own.</summary>
    [EditorSetting("Engine Logs")]
    public bool ShowEngineLogs { get; set; }

    /// <summary>Whether the list follows new entries while it is at the bottom.</summary>
    [EditorSetting("Follow")]
    public bool AutoFollow { get; set; } = true;

    /// <summary>Whether the console clears when a play session starts.</summary>
    [EditorSetting("Clear on Play")]
    public bool ClearOnPlay { get; set; } = true;

    /// <summary>Whether the console clears before a standalone build (Build &amp; Run or Export) starts.</summary>
    [EditorSetting("Clear on Build")]
    public bool ClearOnBuild { get; set; } = true;

    /// <summary>Whether the console clears before a user-code recompile starts.</summary>
    [EditorSetting("Clear on Recompile")]
    public bool ClearOnRecompile { get; set; } = true;

    /// <summary>How many lines of a message an entry in the main list shows at most.</summary>
    [EditorSetting("Entry lines")]
    public int EntryLines
    {
        get;
        set => field = value is >= 1 and <= 6 ? value : 1;
    } = 1;

    /// <summary>How large the Output panel draws log text, in points before the active theme scale.</summary>
    [EditorSetting("Text size")]
    public int TextSize
    {
        get;
        set => field = value is >= 8 and <= 20 ? value : 11;
    } = 11;
}

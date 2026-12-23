using MASS4.Attributes;

namespace Gaya.Ai;

/// <summary>The key that sends a message.</summary>
public enum SendKey
{
    /// <summary>Ctrl or Cmd with Enter; Enter breaks the line.</summary>
    [EnumLabel("Ctrl+Enter")]
    CtrlEnter,

    /// <summary>Enter; Shift+Enter breaks the line.</summary>
    [EnumLabel("Enter")]
    Enter,
}

/// <summary>The visible AI settings, which a project may set for itself.</summary>
[EditorSetting("AI", Id = PageId)]
public sealed class AiPreferences
{
    /// <summary>The stable id of the page.</summary>
    public const string PageId = "gaya.ai.general";

    /// <summary>Turns every AI feature off. Off in the user's own settings wins over what a project says.</summary>
    [EditorSetting("Disable AI", Description =
        "Starts no agent, sends nothing and stops what runs. A project cannot turn it on again.")]
    public bool DisableAi { get; set; }

    /// <summary>The key that sends a message.</summary>
    [EditorSetting("Send messages with", Description = "Enter breaks the line where it does not send.")]
    public SendKey SendWith { get; set; }

    /// <summary>Shows Markdown formatted in the message box.</summary>
    [EditorSetting("Format Markdown while typing", Description =
        "Shows bold, code and headings in the message box. The text that is sent stays the same.")]
    public bool FormatMessage { get; set; }

    /// <summary>Shows what an answer took.</summary>
    [EditorSetting("Show time, tokens and cost", Description = "Below every answer in the Agent panel.")]
    public bool ShowTurnDetails { get; set; }

    /// <summary>Carries the editor of <see cref="AiSettings"/>; it holds no value.</summary>
    [EditorSetting("Providers and models", Description =
        "Claude, Codex, OpenCode, Gemini, Copilot, API keys, favorite models, program paths and environment.")]
    public string Providers { get; set; } = "";
}

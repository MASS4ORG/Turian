namespace Turian.Editor.Core;

/// <summary>
/// The preference naming the editor code opens in, with global and project-specific overrides.
/// </summary>
[Gaya.EditorSetting("External Tools/External Editor", Id = PageId, Scope = Gaya.Sdk.SettingsScope.User,
    Scopes = Gaya.Sdk.SettingsScope.Studio,
    Description = "The editor Studio opens scripts and the project in.")]
public sealed class ExternalEditorSettings
{
    /// <summary>The storage id of the page, shared by Studio and the command line.</summary>
    public const string PageId = "gaya.turian.externalEditor";

    /// <summary>The name of the one stored member, which holds the whole choice.</summary>
    public const string Member = nameof(Editor);

    /// <summary>The name of the stored member holding per-extension external tool rules.</summary>
    public const string FileTypeToolsMember = nameof(FileTypeTools);

    /// <summary>The chosen editor; the default means the operating system's default program.</summary>
    [Gaya.EditorSetting("External Editor", Description = "Choose an installed editor, browse for one, or describe your own.")]
    public ExternalEditorChoice Editor { get; set; } = new();

    /// <summary>Per-extension external tool overrides used when opening matching files.</summary>
    [Gaya.EditorSetting("File Type Tools",
        Description = "Configure external tools per file extension (for example .cs, .json, .hlsl, .png).")]
    public ExternalToolMappings FileTypeTools { get; set; } = ExternalToolMappings.Empty;
}

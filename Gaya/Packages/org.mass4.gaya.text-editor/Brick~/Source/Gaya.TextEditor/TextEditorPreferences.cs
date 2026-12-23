using MASS4.Attributes;

namespace Gaya.TextEditor;

/// <summary>The line breaks a new file can get.</summary>
public enum NewFileLineBreak
{
    /// <summary>A line feed, as on Linux and macOS.</summary>
    [EnumLabel("LF")]
    LineFeed,

    /// <summary>A carriage return and a line feed, as on Windows.</summary>
    [EnumLabel("CRLF")]
    CarriageReturnLineFeed,
}

/// <summary>The encodings a new file can get, in the order of <see cref="TextFile.Formats"/>.</summary>
public enum NewFileEncoding
{
    /// <summary>UTF-8 without a byte order mark.</summary>
    [EnumLabel("UTF-8")]
    Utf8,

    /// <summary>UTF-8 with a byte order mark.</summary>
    [EnumLabel("UTF-8 BOM")]
    Utf8Bom,

    /// <summary>UTF-16, little endian.</summary>
    [EnumLabel("UTF-16 LE")]
    Utf16LittleEndian,

    /// <summary>UTF-16, big endian.</summary>
    [EnumLabel("UTF-16 BE")]
    Utf16BigEndian,
}

/// <summary>The editor's settings page: which files it opens and how it indents and draws them.</summary>
[EditorSetting("Text Editor", Id = PageId)]
public sealed class TextEditorPreferences
{
    /// <summary>The id of the settings page.</summary>
    public const string PageId = "gaya.text-editor";

    /// <summary>The extensions opened as text, separated by spaces, commas or semicolons; case is ignored.</summary>
    [EditorSetting("Extensions", Description = "File extensions the text editor opens, such as .txt .md .json.")]
    public string Extensions { get; set; } = ".txt .md .json .cs .pss .xml .csv .ini .csproj .props .targets .slnx .resx .axaml";

    /// <summary>The columns between tab stops, in a file whose own indentation does not tell.</summary>
    [EditorSetting("Tab size", Description = "A file that is already indented keeps its own style.")]
    public int TabSize { get; set; } = 4;

    /// <summary>Whether Tab inserts spaces instead of a tab character, in a file whose own indentation does not tell.</summary>
    [EditorSetting("Insert spaces", Description = "A file that is already indented keeps its own style.")]
    public bool InsertSpaces { get; set; } = true;

    /// <summary>The line break of a file that has none yet.</summary>
    [EditorSetting("New file line break", Description = "For files without any line break; others keep theirs.")]
    public NewFileLineBreak NewFileLineBreak { get; set; }

    /// <summary>The encoding of a file that is empty.</summary>
    [EditorSetting("New file encoding", Description = "For empty files; others keep theirs.")]
    public NewFileEncoding NewFileEncoding { get; set; }

    /// <summary>Whether lines longer than the editor continue on the next row instead of scrolling sideways.</summary>
    [EditorSetting("Wrap lines")]
    public bool WrapLines { get; set; }

    /// <summary>The font size of the editor, or zero for the theme's.</summary>
    [EditorSetting("Font size", Description = "Zero uses the theme's font size.")]
    public float FontSize { get; set; }

    /// <summary>Font families for code, or empty to use the active font pack or bundled font.</summary>
    [EditorSetting("Code font family", Description = "Empty uses the active font pack or bundled JetBrains Mono.")]
    public string CodeFontFamily { get; set; } = string.Empty;

    /// <summary>The matches after which a search in files stops.</summary>
    [EditorSetting("Search match limit", Description = "Find in Files stops after this many matches.")]
    public int SearchMatchLimit { get; set; } = 10_000;
}

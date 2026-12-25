namespace Turian.Editor.Core;

/// <summary>Where a code or text file goes once the user's editor preference is applied.</summary>
public enum CodeFileRoute
{
    /// <summary>The file is not code or text, or no preference applies: the caller keeps its usual behaviour.</summary>
    Usual,

    /// <summary>The file opens as a studio document.</summary>
    Studio,

    /// <summary>The file opens in the external IDE the user chose, through the project's solution.</summary>
    Ide,

    /// <summary>The built-in editor is chosen but no kind claims the file, so the system's program opens it.</summary>
    SystemBuiltInMissing,
}

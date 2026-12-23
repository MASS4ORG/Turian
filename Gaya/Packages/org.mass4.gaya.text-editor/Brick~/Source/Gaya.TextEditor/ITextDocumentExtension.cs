namespace Gaya.TextEditor;

/// <summary>Adds language features to text documents, such as a language server client; registered in DI.</summary>
public interface ITextDocumentExtension
{
    /// <summary>Starts serving an opened document, or returns null when it does not serve it.</summary>
    /// <param name="document">The open document.</param>
    /// <returns>What stops the service when the document closes, or null.</returns>
    IDisposable? Attach(ITextDocumentHost document);
}

/// <summary>What an extension sees of an open text document.</summary>
public interface ITextDocumentHost
{
    /// <summary>The id of the workspace document.</summary>
    string Id { get; }

    /// <summary>The absolute path of the file.</summary>
    string SourcePath { get; }

    /// <summary>The language of the file by its extension, such as <c>csharp</c>, or <c>plaintext</c>.</summary>
    string LanguageId { get; }

    /// <summary>The editor's state, which only the UI thread may use.</summary>
    TextEditorState State { get; }

    /// <summary>Whether the document may not be edited or saved.</summary>
    bool IsReadOnly { get; }

    /// <summary>Raised after the document was written to its file.</summary>
    event Action? Saved;

    /// <summary>Tells the user something about the document, such as why a refactoring failed; shown in its panel.
    /// Call it on the UI thread.</summary>
    /// <param name="message">The message.</param>
    void ShowNotice(string message)
    {
    }

    /// <summary>Shows or hides the breakpoint column of the document's gutter, where a click sets a breakpoint.</summary>
    /// <param name="show">Whether the column shows.</param>
    void ShowBreakpointGutter(bool show)
    {
    }

    /// <summary>Sets where the document's symbols come from, which the Outline panel lists; null for none.</summary>
    /// <param name="provider">The provider, or null when the extension stops serving the document.</param>
    void SetOutline(IOutlineProvider? provider)
    {
    }
}

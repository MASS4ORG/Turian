namespace Gaya.TextEditor;

/// <summary>How the document is written: its indentation, line break and encoding.</summary>
public sealed partial class TextWorkspaceDocument
{
    // Found in the text or chosen by the user; null follows the settings.
    bool? insertSpaces;
    int? tabSize;
    (string LineBreak, Encoding Encoding, bool HasBom) savedFormat;

    (string LineBreak, Encoding Encoding, bool HasBom) Format => (State.Document.LineBreak, encoding, hasBom);

    TextFileFormat NewFormat => TextFile.Formats[(int)preferences.NewFileEncoding];

    /// <summary>What the encoding of the file is called.</summary>
    internal string EncodingName => TextFile.NameOf(encoding, hasBom);

    /// <summary>Whether the line break can be changed.</summary>
    internal bool CanChangeLineBreak => !IsReadOnly;

    /// <summary>Whether the encoding can be changed; a file that is read-only only for its encoding becomes writable.</summary>
    internal bool CanChangeEncoding => !openedReadOnly;

    /// <summary>Applies the indentation settings to the editor; the style of the file itself goes first.</summary>
    /// <param name="preferences">The current settings.</param>
    public void ApplyPreferences(TextEditorPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var size = Math.Clamp(tabSize ?? preferences.TabSize, 1, 16);
        var spaces = insertSpaces ?? preferences.InsertSpaces;
        if (State.Settings.TabSize != size || State.Settings.InsertSpaces != spaces)
        {
            State.Settings = State.Settings with { TabSize = size, InsertSpaces = spaces };
        }
    }

    /// <summary>Chooses how this document is indented from now on; the existing lines stay.</summary>
    internal void SetIndentation(bool spaces, int size)
    {
        (insertSpaces, tabSize) = (spaces, size);
        ApplyPreferences(preferences);
    }

    /// <summary>Rewrites the indentation of every line in the current style, as one undo step.</summary>
    internal void ConvertIndentation()
    {
        if (!IsReadOnly)
        {
            _ = State.ApplyEdits(Indentation.Convert(State.Document.Buffer, State.Settings), "Convert indentation");
        }
    }

    /// <summary>Chooses the line break the document is saved with.</summary>
    internal void SetLineBreak(string lineBreak)
    {
        if (CanChangeLineBreak)
        {
            State.Document.LineBreak = lineBreak;
            Publish();
        }
    }

    /// <summary>Chooses the encoding the document is saved with.</summary>
    internal void SetEncoding(TextFileFormat format)
    {
        if (CanChangeEncoding)
        {
            (encoding, hasBom, encodingReadOnlyReason) = (format.Encoding, format.HasBom, null);
            ApplyReadOnly();
            Publish();
        }
    }

    // Takes over how the text that was just read is written.
    void AdoptFormat()
    {
        if (State.Document.Buffer.LineCount == 1)
        {
            State.Document.LineBreak = preferences.NewFileLineBreak == NewFileLineBreak.LineFeed ? "\n" : "\r\n";
        }

        (insertSpaces, tabSize) = Indentation.Of(savedText);
        ApplyPreferences(preferences);
        savedFormat = Format;
    }

    // Whether saving would write something else than the file held when it was read or written last.
    bool Differs() => TextDiffers() || savedFormat != Format;
}

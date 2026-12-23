using System.Globalization;

namespace Gaya.TextEditor;

/// <summary>The message of the selected problem and, below it, its file read-only with the problem underlined.</summary>
/// <param name="documents">The open documents, whose current text is shown, or null.</param>
/// <param name="preferences">The code font and size.</param>
sealed class ProblemDetails(OpenTextDocuments? documents, TextEditorPreferences preferences)
{
    const int MaxBytes = 8 * 1024 * 1024;
    const int BinaryProbe = 8_000;

    ProblemEntry? entry;
    TextEditorState? state;
    TextEditorOptions options = TextEditorOptions.Default;
    (ProblemEntry Entry, int Stamp)? shown;
    (string Path, int Version)? read;
    Task<string?>? reading;

    /// <summary>Picks up the selection and the text of its file; call in the build pass.</summary>
    /// <param name="gui">The GUI.</param>
    /// <param name="selected">The selected problem, or null.</param>
    /// <param name="version">The version of the problems; a file read from disk is read again when it changes.</param>
    public void Prepare(Gui gui, ProblemEntry? selected, int version)
    {
        entry = selected;
        if (selected is null)
        {
            (state, shown) = (null, null);
            return;
        }

        var document = documents?.FindByPath(selected.Path);
        var stamp = document?.State.Document.Version ?? version;
        if (shown == (selected, stamp))
        {
            return;
        }

        var text = document?.State.Text ?? ReadFile(gui, selected.Path, version);
        if (text is null)
        {
            (state, shown) = (null, null);
            return;
        }

        shown = (selected, stamp);
        state = Editor(selected, text);
    }

    // Null while the file is read, and for one that is missing, binary or very large.
    string? ReadFile(Gui gui, string path, int version)
    {
        if (read != (path, version))
        {
            read = (path, version);
            reading = Task.Run(() => Load(path));
        }

        if (reading is { IsCompleted: true })
        {
            return reading.Result;
        }

        gui.RequestFrameIn(0.05f);
        return null;
    }

    static string? Load(string path)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: <= MaxBytes })
            {
                return null;
            }

            var text = TextFile.Decode(File.ReadAllBytes(path)).Text;
            return text.AsSpan(0, Math.Min(text.Length, BinaryProbe)).Contains('\0') ? null : text;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static TextEditorState Editor(ProblemEntry entry, string text)
    {
        var language = LocalLanguageServices.ForLanguage(TextLanguages.ForPath(entry.Path));
        var editor = new TextEditorState(text, new LanguageServices { Highlighter = language.Highlighter })
        {
            Settings = new TextEditorSettings { ReadOnly = true },
        };
        var buffer = editor.Document.Buffer;
        var line = Math.Clamp(entry.Problem.Line - 1, 0, buffer.LineCount - 1);
        var start = Math.Clamp(buffer.LineStart(line) + entry.Problem.Column - 1, 0, buffer.Length);
        var end = start;
        while (end < buffer.Length && (char.IsLetterOrDigit(buffer[end]) || buffer[end] == '_'))
        {
            end++;
        }

        editor.Language = editor.Language with
        {
            Diagnostics = new Underline(new TextDiagnostic(start, Math.Max(1, end - start), entry.Problem.Severity,
                entry.Problem.Message)),
        };
        editor.RevealOffset(start);
        return editor;
    }

    /// <summary>Draws the pane; nothing without a selected problem.</summary>
    public void Draw(Gui gui)
    {
        if (entry is not { } selected)
        {
            return;
        }

        var theme = ThemeTokens.Current;
        var problem = selected.Problem;
        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(theme.Scale(theme.Gap))
                   .Padding(theme.Scale(theme.Gap), 0f).Enter())
        {
            gui.DrawText(problem.Message, theme.Text(12f), theme.Ink, wrapWidth: TextLayoutOptions.FillWidth, centerInRect: false);
            gui.DrawText(string.Create(CultureInfo.InvariantCulture,
                    $"{problem.Code}  {selected.Label}({problem.Line},{problem.Column})").Trim(), theme.Text(11f),
                theme.InkDim, centerInRect: false);
            using (gui.Node(-1, -1, ProblemsPanel.PanelId + "/code").Expand().Enter())
            {
                Code(gui);
            }
        }
    }

    void Code(Gui gui)
    {
        if (state is null)
        {
            return;
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            CodeFont.Apply(gui.Fonts, preferences.CodeFontFamily);
            var fontSize = Math.Max(0f, preferences.FontSize);
            if (Math.Abs(options.FontSize - fontSize) > 0.01f)
            {
                options = new TextEditorOptions { FontSize = fontSize };
            }
        }

        _ = gui.TextEditor(state, options, id: ProblemsPanel.PanelId + "/code/editor");
    }

    sealed class Underline(TextDiagnostic diagnostic) : IDiagnosticsProvider
    {
        public Task<IReadOnlyList<TextDiagnostic>> GetDiagnosticsAsync(TextSnapshot snapshot,
            CancellationToken cancellation) => Task.FromResult<IReadOnlyList<TextDiagnostic>>([diagnostic]);
    }
}

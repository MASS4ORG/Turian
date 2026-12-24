using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor;

/// <summary>
/// The panel of one text document: banners about its state, the go-to-line box and the editor. It looks the document
/// up each frame, so a tab opened again under the same id is picked up.
/// </summary>
/// <param name="documents">The open text documents.</param>
/// <param name="preferences">The settings the editor follows.</param>
/// <param name="documentId">The id of the panel's document.</param>
/// <param name="logger">Where a change that could not be staged is reported, or null for none.</param>
/// <param name="notifications">Tells the user about failures and reloads, or null.</param>
public sealed class TextEditorPanel(OpenTextDocuments documents, TextEditorPreferences preferences, string documentId,
    ILogger? logger = null, INotifications? notifications = null) : IPanel
{
    /// <summary>The panel's id in the dock layout.</summary>
    public const string PanelId = "gaya.text.editor";

    const float FontSizeTolerance = 0.01f;

    readonly HunkActions actions = new($"gaya.text/{documentId}", logger ?? NullLogger.Instance, notifications);
    TextWorkspaceDocument? document;
    TextEditorOptions options = TextEditorOptions.Default;
    DiffHunk? tinted;
    Action? pending;
    bool goToOpen;
    bool goToFocus;
    bool editorFocus;
    long lastFrame = -2;
    string goToText = string.Empty;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        // Both passes draw the same document, whatever happens to the tab between them.
        if (gui.Pass == Pass.Pass1Build)
        {
            CodeFont.Apply(gui.Fonts, preferences.CodeFontFamily);
            BeginFrame(gui);
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            if (document is { IsDisposed: false } open)
            {
                Draw(gui, open);
            }
        }
    }

    // What a click asked for runs here, between the two passes of two frames, never in the middle of drawing.
    void BeginFrame(Gui gui)
    {
        var action = pending;
        pending = null;
        action?.Invoke();
        actions.BeginFrame();

        document = documents.Find(documentId) is { IsDisposed: false } open ? open : null;
        if (document is null)
        {
            return;
        }

        // The keyboard follows the tab the user switches to, unless another control has it.
        editorFocus |= gui.FrameNumber > lastFrame + 1 && !goToOpen && !document.GoToLineRequested
            && gui.Focus.CurrentFocusedId?.StartsWith("gaya.text/", StringComparison.Ordinal) != false;
        lastFrame = gui.FrameNumber;
        document.ApplyPreferences(preferences);
        document.BeginFrame();
        document.CheckSource();
        editorFocus |= document.OpenWaitingFixes();
        document.Marks?.Update();
        if (document.Marks is { IsWaiting: true } || actions.IsBusy)
        {
            gui.RequestFrameIn(0.1);
        }

        if (document.GoToLineRequested)
        {
            document.GoToLineRequested = false;
            goToOpen = true;
            goToFocus = true;
            goToText = string.Empty;
        }

        var fontSize = Math.Max(0f, preferences.FontSize);
        if (Math.Abs(options.FontSize - fontSize) > FontSizeTolerance
            || options.Breakpoints != document.HasBreakpointGutter || options.WordWrap != preferences.WrapLines
            || tinted != document.Marks?.Shown)
        {
            tinted = document.Marks?.Shown;
            options = new TextEditorOptions
            {
                FontSize = fontSize,
                Breakpoints = document.HasBreakpointGutter,
                WordWrap = preferences.WrapLines,
                LineAppearance = tinted is null ? null : AppearanceOf,
            };
        }
    }

    // The lines of the change shown in place are tinted like in a comparison.
    LineAppearance AppearanceOf(int line) => new(line + 1,
        tinted is { } hunk && line >= hunk.AfterStart && line < hunk.AfterStart + hunk.AfterCount
            ? LineChangeKind.Added : LineChangeKind.None);

    void Draw(Gui gui, TextWorkspaceDocument open)
    {
        pending = DocumentBanners.Draw(gui, open, notifications) ?? pending;
        if (goToOpen)
        {
            GoTo(gui, open);
        }

        using (gui.Node(-1, -1, $"gaya.text/{documentId}/body").Expand().Enter())
        {
            var editor = gui.TextEditor(open.State, options, id: $"gaya.text/{documentId}");
            if (editorFocus && gui.Pass == Pass.Pass2Render)
            {
                editorFocus = false;
                gui.RequestFocus(editor.Node.Id);
            }

            if (open.Marks is { Shown: { } hunk, Current: { } changes } marks
                && actions.Draw(gui, open.State, changes, hunk,
                    marks.Staging is { } files ? (files, open.SourcePath) : null) is { } action)
            {
                pending = action;
                gui.RequestFrame();
            }
        }
    }

    // A one-line box above the editor: Enter jumps to the typed position, Escape closes the box.
    void GoTo(Gui gui, TextWorkspaceDocument open)
    {
        var theme = ThemeTokens.Current;
        var gap = theme.Scale(theme.Gap);
        using (gui.Node(Size.Expand(), Size.FitContent(), "gaya.text.goto").Direction(Axis.Horizontal).Gap(gap)
                   .Padding(gap, gap / 2f).AlignContentY(0.5f).Enter())
        {
            gui.Label("Go to line");
            var field = gui.TextInput(ref goToText, "line or line:column", grabFocus: goToFocus,
                id: "gaya.text.goto/input");
            field.Width(Size.Expand());
            if (gui.Pass != Pass.Pass2Render)
            {
                return;
            }

            goToFocus = false;
            if (field.Submitted && GoToLine.TryParse(goToText, out var line, out var column))
            {
                pending = () => open.Reveal(line, column);
                CloseGoTo();
            }
            else if (gui.HasFocus(field.Id) && gui.Input.IsKeyPressed(KeyboardKey.Escape))
            {
                CloseGoTo();
            }
        }
    }

    void CloseGoTo()
    {
        goToOpen = false;
        editorFocus = true;
    }
}

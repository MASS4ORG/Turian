using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor;

/// <summary>The panel of one comparison: a header with the changes and both versions, which scroll together.</summary>
/// <param name="documents">The open documents.</param>
/// <param name="preferences">The settings the editors follow.</param>
/// <param name="opener">Opens the compared file, or null when the host cannot.</param>
/// <param name="workspace">The workspace whose root the shown path is relative to, or null for a full path.</param>
/// <param name="documentId">The id of the panel's document.</param>
/// <param name="logger">Where a change that could not be staged is reported, or null for none.</param>
/// <param name="notifications">Tells the user about failures and reloads, or null.</param>
public sealed class DiffPanel(OpenTextDocuments documents, TextEditorPreferences preferences, ISourceOpener? opener,
    IWorkspaceContext? workspace, string documentId, ILogger? logger = null, INotifications? notifications = null) : IPanel
{
    readonly string id = $"gaya.text.diff/{documentId}";
    readonly DiffScroll scroll = new();
    readonly HunkActions actions = new($"gaya.text.diff/{documentId}", logger ?? NullLogger.Instance, notifications);
    DiffHunk? hovered;
    DiffHunk? shown;
    DiffDocument? document;
    Action? pending;
    (TextEditorOptions Before, TextEditorOptions After)? options;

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
            if (document is not { } open)
            {
                return;
            }

            Header(gui, open);
            Banners(gui, open);
            if (open.Content is null)
            {
                if (open.Message is { } message)
                {
                    gui.Label(message).Padding(ThemeTokens.Current.Scale(ThemeTokens.Current.Gap));
                }

                return;
            }

            Columns(gui, open);
        }
    }

    // What a click asked for runs here, between the two passes of two frames, never in the middle of drawing.
    void BeginFrame(Gui gui)
    {
        var action = pending;
        pending = null;
        action?.Invoke();
        actions.BeginFrame();

        document = documents.FindDiff(documentId) is { IsDisposed: false } open ? open : null;
        if (document is null)
        {
            return;
        }

        if (document.Working is { } working)
        {
            working.ApplyPreferences(preferences);
            working.BeginFrame();
            working.CheckSource();
        }

        document.Update();
        if (document.IsWaiting || actions.IsBusy)
        {
            gui.RequestFrameIn(0.05);
        }

        var tabSize = Math.Clamp(preferences.TabSize, 1, 16);
        foreach (var state in (ReadOnlySpan<TextEditorState>)[document.Before, document.After])
        {
            if (state.Settings.TabSize != tabSize)
            {
                state.Settings = state.Settings with { TabSize = tabSize };
            }
        }

        var fontSize = Math.Max(0f, preferences.FontSize);
        if (options is not { } current || Math.Abs(current.Before.FontSize - fontSize) > 0.01f)
        {
            var shared = new TextEditorOptions { FontSize = fontSize, HighlightCurrentLine = false };
            options = (shared with { LineAppearance = line => document?.Content?.BeforeAt(line) ?? default },
                shared with { LineAppearance = line => document?.AfterAt(line) ?? default });
        }
    }

    void Banners(Gui gui, DiffDocument open)
    {
        if (open.Working is { } working)
        {
            pending = DocumentBanners.Draw(gui, working, notifications) ?? pending;
        }
    }

    void Header(Gui gui, DiffDocument open)
    {
        var theme = ThemeTokens.Current;
        var gap = theme.Scale(theme.Gap);
        using (gui.Node(Size.Expand(), Size.FitContent(), id + "/header").Direction(Axis.Horizontal).Gap(gap)
                   .Padding(gap, gap / 2f).AlignContentY(0.5f).Enter())
        {
            gui.Label(SourcePaths.Label(open.ComparedPath, workspace?.RootPath)).Width(Size.Expand());
            if (open.Content is { Changes.Hunks.Count: > 0 } content)
            {
                if (open.Message is { } message)
                {
                    gui.Label(message);
                }

                gui.DrawText($"+{content.Added}", theme.Text(12f), theme.Status(StatusKind.Created).Color);
                gui.DrawText($"−{content.Removed}", theme.Text(12f), theme.Status(StatusKind.Deleted).Color);
                Action(gui, "Previous", "previous", () => open.GoToChange(forward: false));
                Action(gui, "Next", "next", () => open.GoToChange(forward: true));
                if (content.Unchanged.Count > 0)
                {
                    Action(gui, open.ShowsAll ? "Only Changes" : "Whole File", "all",
                        () => open.ShowsAll = !open.ShowsAll);
                }
            }
            else if (open is { Content: not null, Message: { } message })
            {
                gui.Label(message);
            }

            if (opener is not null && open.HasFile)
            {
                Action(gui, "Open File", "open", () => _ = opener.OpenAsync(open.ComparedPath, open.CurrentLine()));
            }
        }
    }

    void Action(Gui gui, string label, string name, Action action)
    {
        if (gui.Button(label, id: $"{id}/{name}").Clicked)
        {
            pending = action;
            gui.RequestFrame();
        }
    }

    void Columns(Gui gui, DiffDocument open)
    {
        if (options is not { } both)
        {
            return;
        }

        using (gui.Node(-1, -1, id + "/columns").Expand().Direction(Axis.Horizontal).Enter())
        {
            Column(gui, open, open.Before, both.Before, "before");
            using (gui.Node(ThemeTokens.Current.Scale(1f), Size.Expand(), id + "/line").Enter())
            {
                gui.DrawBackgroundRect(ThemeTokens.Current.Divider);
            }

            Column(gui, open, open.After, both.After, "after");
        }
    }

    void Column(Gui gui, DiffDocument open, TextEditorState state, TextEditorOptions sideOptions, string name)
    {
        var column = gui.Node(-1, -1, $"{id}/{name}/body").Expand();
        using (column.Enter())
        {
            gui.TextEditor(state, sideOptions, id: $"{id}/{name}");
            if (gui.Pass == Pass.Pass2Render && open.Content is { } content && scroll.Follow(open, content, state))
            {
                gui.RequestFrame();
            }

            if (ReferenceEquals(state, open.After) && open is { IsCurrent: true, Content.Changes: { } changes })
            {
                Actions(gui, open, changes, column.InnerRect);
            }
        }
    }

    // The buttons of the change under the pointer, or else of the one the caret is on.
    void Actions(Gui gui, DiffDocument open, TextChanges changes, Rect column)
    {
        var state = open.After;
        if (gui.Pass == Pass.Pass1Build)
        {
            shown = hovered is { } pointed && changes.Hunks.Contains(pointed) ? pointed
                : changes.At(open.CurrentLine() - 1);
        }

        if (shown is { } hunk && actions.Draw(gui, state, changes, hunk,
                open.Staging is { } files ? (files, open.ComparedPath) : null) is { } action)
        {
            pending = action;
            gui.RequestFrame();
        }

        var pointer = gui.LocalMousePosition;
        if (gui.Pass != Pass.Pass2Render || actions.Contains(pointer))
        {
            return;
        }

        var before = hovered;
        hovered = column.Contains(pointer) ? HunkAt(state, changes, pointer.Y - column.Y) : null;
        if (hovered != before)
        {
            gui.RequestFrame();
        }
    }

    static DiffHunk? HunkAt(TextEditorState state, TextChanges changes, float y)
    {
        foreach (var hunk in changes.Hunks)
        {
            var rows = Math.Max(hunk.BeforeCount, hunk.AfterCount);
            var top = state.LineTop(hunk.AfterStart) - (hunk.AfterCount == 0 ? rows * state.RowHeight : 0f);
            if (y >= top && y < top + rows * state.RowHeight)
            {
                return hunk;
            }
        }

        return null;
    }
}

/// <summary>Carries the scroll position and the opened folds of one column over to the other.</summary>
sealed class DiffScroll
{
    readonly (float X, float Y)[] seen = new (float, float)[2];
    readonly bool[] pushed = new bool[2];

    /// <summary>Looks at a column after it handled its input and moves the other one along.</summary>
    /// <returns>Whether the other column changed and has to be drawn again.</returns>
    public bool Follow(DiffDocument document, DiffContent content, TextEditorState state)
    {
        var side = ReferenceEquals(state, document.Before) ? 0 : 1;
        var other = side == 0 ? document.After : document.Before;
        var moved = false;
        foreach (var range in content.Unchanged)
        {
            // Only the column that was just drawn took input, so its folds are the ones that count.
            var (own, facing) = side == 0 ? (range.Before, range.After) : (range.After, range.Before);
            if (document.IsCurrent && state.IsFolded(own.StartLine) != other.IsFolded(facing.StartLine))
            {
                moved |= other.ToggleFold(facing.StartLine);
            }
        }

        var now = (state.ScrollX, state.ScrollY);
        var follows = pushed[side];
        pushed[side] = false;
        if (follows || Same(now, seen[side]))
        {
            // A column with shorter lines stops earlier, which must not pull the other one back.
            seen[side] = now;
            return moved;
        }

        seen[side] = now;
        (other.ScrollX, other.ScrollY) = now;
        pushed[1 - side] = true;
        return true;
    }

    static bool Same((float X, float Y) left, (float X, float Y) right) =>
        Math.Abs(left.X - right.X) < 0.01f && Math.Abs(left.Y - right.Y) < 0.01f;
}

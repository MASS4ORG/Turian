namespace Gaya.TextEditor;

/// <summary>
/// The buttons that float over the top right corner of a change to stage it, take it out of the staging area or put
/// the older lines back.
/// </summary>
/// <param name="id">The id of the panel's nodes.</param>
/// <param name="logger">Where a failure to stage is reported.</param>
/// <param name="notifications">Tells the user about it, or null.</param>
sealed class HunkActions(string id, ILogger logger, INotifications? notifications)
{
    const float RightMargin = 18f;
    const int ZIndex = 50;

    volatile bool busy;
    float left;
    Rect bounds;

    /// <summary>Whether a change is being staged.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Takes over what the staging reported, so that both passes of a frame draw the same.</summary>
    public void BeginFrame() => IsBusy = busy;

    /// <summary>Draws the buttons of a change; call inside a node that holds only the editor.</summary>
    /// <param name="gui">The GUI.</param>
    /// <param name="state">The editor that shows the change.</param>
    /// <param name="changes">The changes of the text the editor shows now.</param>
    /// <param name="hunk">One of them.</param>
    /// <param name="staging">Where to stage it and the path of the file, or null when it cannot be staged.</param>
    /// <returns>What a click asked for, to run before the next frame; or null.</returns>
    public Action? Draw(Gui gui, TextEditorState state, TextChanges changes, DiffHunk hunk,
        (IStagedFiles Files, string Path)? staging)
    {
        var theme = ThemeTokens.Current;
        var isStaged = changes.Staged.Contains(hunk);
        var canRestore = changes.HasBefore && !state.Settings.ReadOnly;
        if (staging is null && !canRestore)
        {
            return null;
        }

        var gap = state.Gaps.FirstOrDefault(gap => gap.Line == hunk.AfterStart).Rows;
        var top = Math.Max(0f, state.LineTop(hunk.AfterStart) - gap * state.RowHeight);
        Action? action = null;
        var editor = gui.CurrentNode;
        var bar = gui.Node(Size.FitContent(), Size.FitContent(), $"{id}/hunk").Absolute(left, top)
            .Direction(Axis.Horizontal).Gap(theme.Scale(2f)).Padding(theme.Scale(2f));
        bar.BlockInput();
        using (bar.Enter())
        {
            gui.SetZIndex(ZIndex);
            if (gui.Pass == Pass.Pass2Render)
            {
                bounds = bar.Rect;
                var right = Math.Max(0f, editor.InnerRect.W - bounds.W - theme.Scale(RightMargin));
                if (Math.Abs(left - right) > 0.5f)
                {
                    left = right;
                    gui.RequestFrame();
                }
            }

            gui.DrawBackgroundRect(theme.Panel, theme.Scale(theme.Radius));
            if (staging is { } target
                && gui.Button(isStaged ? "Unstage" : "Stage", id: $"{id}/hunk/stage", enabled: !IsBusy).Clicked)
            {
                action = () => Stage(changes, hunk, !isStaged, target);
            }

            if (canRestore && gui.Button("Restore", id: $"{id}/hunk/restore", enabled: !IsBusy).Clicked)
            {
                action = () =>
                {
                    state.ApplyEdits([changes.Restore(state.Document.Buffer, hunk)], "Restore change");
                    if (isStaged && staging is { } from)
                    {
                        Stage(changes, hunk, false, from);
                    }
                };
            }
        }

        return action;
    }

    /// <summary>
    /// Whether a point lies on the buttons as last drawn, so that they stay while the pointer is on them.
    /// </summary>
    public bool Contains(Vector2 point) => bounds.Contains(point);

    /// <summary>Stages a change or takes it out, off the UI thread.</summary>
    internal void Stage(TextChanges changes, DiffHunk hunk, bool stage, (IStagedFiles Files, string Path) target)
    {
        busy = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await target.Files.WriteStagedAsync(target.Path, changes.Stage(hunk, stage), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "A change of {Path} was not staged", target.Path);
                notifications?.Show(exception.Message, StatusKind.Error);
            }
            finally
            {
                busy = false;
            }
        });
    }
}

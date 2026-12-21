using System.Globalization;

namespace Gaya.Host;

/// <summary>
/// Shows the output of the current task run as it streams in, with its state and exit code. Stop and Re-run sit in the
/// header, and a source location in a line, such as a compiler error, opens through the host's source opener.
/// </summary>
/// <param name="runner">The runs to show and control.</param>
/// <param name="opener">Opens a source location; null leaves locations as plain text.</param>
/// <param name="logger">Where a failed open is reported.</param>
/// <param name="localization">Translates the panel's text; null leaves it in English.</param>
public sealed class TasksPanel(TaskRunner runner, ISourceOpener? opener, ILogger logger,
    IShellLocalization? localization = null) : IPanel
{
    /// <summary>The panel's id in the dock layout and the View menu.</summary>
    public const string PanelId = TaskCommands.PanelId;

    const string ScrollId = PanelId + "/log";

    TaskRun? shown;
    IReadOnlyList<TaskOutputLine> lines = [];
    bool followTail = true;
    float priorMax;
    int first;
    int end;
    Font? mono;
    float monoSize;
    Task<bool>? opening;
    string? openError;

    static ThemeTokens Theme => ThemeTokens.Current;

    string T(string source) => localization?.T(source) ?? source;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var run = runner.Current;
        if (run is null)
        {
            gui.DrawText(T(L("No task has run yet. Use Tasks: Run Task… to start one.")), centerInRect: false);
            return;
        }

        var size = Theme.Text(12f);
        var rowHeight = Theme.Scale(size * 1.3f);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(run);
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            Status(gui, run);
            Log(gui, size, rowHeight);
        }

        if (run.IsRunning)
        {
            gui.RequestFrame();
        }
    }

    /// <inheritdoc />
    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        var run = runner.Current;
        if (runner.Runs.Count > 1)
        {
            foreach (var other in runner.Runs)
            {
                if (gui.Button(other.Definition.Label, classes: ReferenceEquals(other, run) ? ["primary"] : null,
                    id: PanelId + "/select/" + other.Definition.Id))
                {
                    runner.Select(other.Definition.Id);
                }
            }
        }

        if (gui.Button(T(L("Stop")), enabled: run?.IsRunning == true, id: PanelId + "/stop") && run is not null)
        {
            run.Terminate();
        }

        if (gui.Button(T(L("Re-run")), enabled: run is not null, id: PanelId + "/rerun"))
        {
            runner.Rerun();
        }
    }

    void Prepare(TaskRun run)
    {
        if (!ReferenceEquals(run, shown))
        {
            shown = run;
            followTail = true;
            priorMax = 0f;
            openError = null;
        }

        lines = run.Lines();
        CompleteOpen();
    }

    void Status(Gui gui, TaskRun run)
    {
        var code = run.ExitCode;
        var (text, color) = code switch
        {
            null => (T(L("Running…")), Theme.InkDim),
            _ when run.WasTerminated => (T(L("Terminated")), Theme.Warning),
            0 => (T(L("Finished, exit code 0")), Theme.Success),
            _ => (string.Format(CultureInfo.CurrentCulture, T(L("Failed, exit code {0}")), code), Theme.Error),
        };

        using (gui.Node(-1, Theme.Scale(Theme.RowHeight), PanelId + "/status").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(Theme.Gap)).AlignContentY(0.5f).Enter())
        {
            gui.DrawText(run.Definition.Label, Theme.Text(12f), Theme.Ink, centerInRect: false);
            gui.DrawText(text, Theme.Text(12f), color, centerInRect: false);
            if (openError is { } error)
            {
                gui.DrawText(error, Theme.Text(12f), Theme.Error, centerInRect: false);
            }
        }
    }

    void Log(Gui gui, float size, float rowHeight)
    {
        using (gui.Node(-1, -1, ScrollId).Expand().Enter())
        {
            if (gui.Pass == Pass.Pass1Build)
            {
                Plan(gui, rowHeight);
            }

            gui.ScrollY();
            Spacer(gui, first * rowHeight);
            var font = Mono(size);
            for (var index = first; index < end; index++)
            {
                Row(gui, index, lines[index], size, rowHeight, font);
            }

            Spacer(gui, (lines.Count - end) * rowHeight);
            if (gui.Pass == Pass.Pass2Render)
            {
                FollowTail(gui);
            }
        }
    }

    void Plan(Gui gui, float rowHeight)
    {
        var state = gui.GetScrollState(ScrollId);
        var height = state?.ViewportSize.Y ?? 0f;
        var offset = followTail ? MathF.Max(0f, lines.Count * rowHeight - height) : state?.ScrollOffset.Y ?? 0f;
        var visible = MathF.Max(height, Theme.Scale(200f));
        first = Math.Clamp((int)(offset / rowHeight) - 3, 0, lines.Count);
        end = Math.Clamp((int)((offset + visible) / rowHeight) + 4, first, lines.Count);
    }

    static void Spacer(Gui gui, float height)
    {
        if (height > 0f)
        {
            using (gui.Node(-1, height).ExpandWidth().Enter())
            {
            }
        }
    }

    void Row(Gui gui, int index, TaskOutputLine line, float size, float rowHeight, Font font)
    {
        var id = $"{PanelId}/line{index}";
        var color = line.IsError ? Theme.LogError : Theme.Ink;
        using (gui.Node(-1, rowHeight, id).ExpandWidth().Direction(Axis.Horizontal).AlignContentY(0.5f).Enter())
        {
            var position = 0;
            for (var number = 0; number < line.Links.Count; number++)
            {
                var link = line.Links[number];
                Segment(gui, line.Text[position..link.Start], size, color, font);
                Link(gui, $"{id}/link{number}", line.Text.Substring(link.Start, link.Length), link, size, rowHeight, font);
                position = link.Start + link.Length;
            }

            Segment(gui, line.Text[position..], size, color, font);
        }
    }

    static void Segment(Gui gui, string text, float size, Color color, Font font)
    {
        if (text.Length > 0)
        {
            gui.DrawText(text, size, color, font, centerInRect: false);
        }
    }

    void Link(Gui gui, string id, string text, TaskOutputLink link, float size, float rowHeight, Font font)
    {
        using (gui.Node(-1, rowHeight, id).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            gui.DrawText(text, size, hot ? Theme.AccentHover : Theme.Link, font, centerInRect: false);
            if (gui.Pass == Pass.Pass2Render && hot && interactable.OnClick())
            {
                Open(link);
            }
        }
    }

    // Keeps the view on the newest line until the user scrolls up, and resumes once they scroll back down.
    void FollowTail(Gui gui)
    {
        if (gui.GetScrollState(ScrollId) is not { } state)
        {
            return;
        }

        var max = state.MaxScroll.Y;
        var atBottom = max < 1f || MathF.Abs(state.ScrollOffset.Y - max) < 1f;
        if (!atBottom && state.ScrollOffset.Y < priorMax - 1f)
        {
            followTail = false;
        }
        else if (atBottom)
        {
            followTail = true;
        }

        if (followTail)
        {
            var before = state.ScrollOffset.Y;
            gui.ScrollToBottom(ScrollId);
            if (MathF.Abs(before - state.ScrollOffset.Y) > 0.5f)
            {
                gui.RequestFrame();
            }
        }

        priorMax = max;
    }

    Font Mono(float size)
    {
        if (mono is null || MathF.Abs(size - monoSize) > 0.01f)
        {
            mono?.Dispose();
            mono = Font.FromFamilyName("monospace", size);
            monoSize = size;
        }

        return mono;
    }

    void Open(TaskOutputLink link)
    {
        if (opener is null || opening is { IsCompleted: false })
        {
            return;
        }

        openError = null;
        opening = opener.OpenAsync(link.Path, link.Line, link.Column);
    }

    void CompleteOpen()
    {
        if (opening is not { IsCompleted: true } completed)
        {
            return;
        }

        opening = null;
        try
        {
            if (!completed.GetAwaiter().GetResult())
            {
                openError = T(L("The file could not be opened."));
            }
        }
        catch (Exception error)
        {
            openError = error.Message;
            logger.LogWarning(error, "Opening a location from the task output failed");
        }
    }
}

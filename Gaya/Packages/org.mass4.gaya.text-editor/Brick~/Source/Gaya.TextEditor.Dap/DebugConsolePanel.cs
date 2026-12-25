namespace Gaya.TextEditor.Dap;

/// <summary>
/// The debug console: what the debuggee and the adapter write, colored by category, and a prompt that evaluates what the user
/// types in the selected frame, or in the program's global scope while it runs. The view follows the newest line until the user
/// scrolls up.
/// </summary>
/// <param name="controller">The debugging whose console is shown.</param>
public sealed class DebugConsolePanel(DebugController controller) : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = DebugPanelIds.Console;

    const string ScrollId = PanelId + "/log";

    readonly List<string> history = [];
    IReadOnlyList<ConsoleLine> lines = [];
    int shownVersion = -1;
    string input = string.Empty;
    int recalled = -1;
    bool followTail = true;
    float priorMax;
    int first;
    int end;

    static ThemeTokens Theme => ThemeTokens.Current;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        var size = Theme.Text(12f);
        var rowHeight = Theme.Scale(size * 1.3f);
        if (gui.Pass == Pass.Pass1Build && shownVersion != controller.Version)
        {
            shownVersion = controller.Version;
            lines = controller.Console;
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            Log(gui, size, rowHeight);
            Prompt(gui);
        }
    }

    /// <summary>The color of a line of a category.</summary>
    internal static Color ColorOf(string category) => category switch
    {
        "stderr" or "error" => Theme.LogError,
        "important" => Theme.Warning,
        "input" => Theme.InkDim,
        _ => Theme.Ink,
    };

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
            for (var index = first; index < end; index++)
            {
                var line = lines[index];
                var text = line.Category == "input" ? "> " + line.Text : line.Text;
                using (gui.Node(-1, rowHeight, $"{PanelId}/line{index}").ExpandWidth().AlignContentY(0.5f).Enter())
                {
                    gui.DrawText(text, size, ColorOf(line.Category), centerInRect: false);
                }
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

    void Prompt(Gui gui)
    {
        var text = input;
        var field = gui.TextInput(ref text, "Evaluate an expression, then Enter", id: PanelId + "/input");
        field.Width(Size.Expand());
        input = text;
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (field.Submitted && input.Trim().Length > 0)
        {
            history.Add(input);
            recalled = -1;
            _ = controller.EvaluateInConsoleAsync(input);
            input = string.Empty;
            followTail = true;
        }
        else if (gui.HasFocus(field.Id))
        {
            Recall(gui);
        }
    }

    void Recall(Gui gui)
    {
        if (gui.Input.IsKeyPressed(KeyboardKey.Up) && history.Count > 0)
        {
            recalled = recalled < 0 ? history.Count - 1 : Math.Max(0, recalled - 1);
            input = history[recalled];
        }
        else if (gui.Input.IsKeyPressed(KeyboardKey.Down) && recalled >= 0)
        {
            recalled++;
            input = recalled < history.Count ? history[recalled] : string.Empty;
            recalled = recalled < history.Count ? recalled : -1;
        }
    }
}

using System.Runtime.CompilerServices;

namespace Gaya.Ai;

/// <summary>
/// The history of a conversation. Entries far outside the view are only a blank of their last height, so a long chat
/// stays cheap; the newest one is followed until the user scrolls up.
/// </summary>
public sealed partial class ChatPanel
{
    const string LogId = PanelId + "/log";
    const float Overscan = 600f;
    const float GuessedHeight = 60f;

    // How many entries out of view are measured in one frame, so that opening a long chat does not freeze.
    const int MeasureBatch = 100;

    sealed class Measured
    {
        public object? Stamp;
        public float Width;
        public float Height;
    }

    ConditionalWeakTable<ChatEntry, Measured> measured = [];
    readonly HashSet<ChatEntry> expanded = [];
    IReadOnlyList<ChatEntry> entries = [];
    bool[] drawn = [];
    float[] blanks = [];
    bool followTail = true;
    float priorMax;
    float logWidth;

    void ResetTranscript()
    {
        measured = [];
        expanded.Clear();
        followTail = true;
        priorMax = 0;
    }

    // Decides which entries are built, from the scroll position of the last frame.
    void PrepareTranscript(Gui gui)
    {
        entries = model.Current?.Entries.ToArray() ?? [];
        drawn = new bool[entries.Count];
        blanks = new float[entries.Count];
        var state = gui.GetScrollState(LogId);
        var (top, height) = state is null ? (0f, 0f) : (state.ScrollOffset.Y, state.ViewportSize.Y);
        var gap = Theme.Scale(Theme.Gap);

        // While the tail is followed, the view is wherever the end is, whatever the offset still says.
        if (followTail)
        {
            var total = entries.Sum(entry =>
                (measured.TryGetValue(entry, out var last) ? last.Height : GuessedHeight) + gap);
            top = Math.Max(0f, total - height);
        }

        if (Place(top, Math.Max(height, 600f), gap))
        {
            gui.RequestFrame();
        }
    }

    // Which entries are in or near the view, and how high a blank stands for each other one. Returns whether some are
    // still not measured.
    bool Place(float top, float height, float gap)
    {
        var y = 0f;
        var unknown = new List<int>();
        for (var i = 0; i < entries.Count; i++)
        {
            var known = KnownHeight(entries[i]);
            blanks[i] = known < 0 ? GuessedHeight : known;
            drawn[i] = i == entries.Count - 1 || (y + blanks[i] > top - Overscan && y < top + height + Overscan);
            if (known < 0 && !drawn[i])
            {
                unknown.Add(i);
            }

            y += blanks[i] + gap;
        }

        // The end of the chat is read first.
        foreach (var i in unknown.TakeLast(MeasureBatch))
        {
            drawn[i] = true;
        }

        return unknown.Count > MeasureBatch;
    }

    // The height the entry had when it last looked like this, or less than zero.
    float KnownHeight(ChatEntry entry) =>
        measured.TryGetValue(entry, out var value) && Equals(value.Stamp, StampOf(entry))
        && MathF.Abs(value.Width - logWidth) < 1f
            ? value.Height
            : -1f;

    object StampOf(ChatEntry entry) => entry switch
    {
        StreamedEntry streamed => (streamed.Text.Length, expanded.Contains(entry), Theme.Zoom, Theme.TextScale),
        ToolEntry tool => (tool.Call, expanded.Contains(entry), Theme.Zoom, Theme.TextScale),
        PlanEntry plan => (plan.Steps, false, Theme.Zoom, Theme.TextScale),
        _ => (0, false, Theme.Zoom, Theme.TextScale),
    };

    void Transcript(Gui gui)
    {
        using (gui.Node(-1, -1, LogId).Expand().Enter())
        {
            gui.ScrollY();
            using (gui.Node(-1, -1, LogId + "/content").ExpandWidth().Direction(Axis.Vertical)
                       .Gap(Theme.Scale(Theme.Gap)).Enter())
            {
                if (gui.Pass == Pass.Pass2Render)
                {
                    var width = gui.CurrentNode.Rect.W;
                    if (MathF.Abs(width - logWidth) >= 1f)
                    {
                        logWidth = width;
                        gui.RequestFrame();
                    }
                }

                for (var i = 0; i < entries.Count; i++)
                {
                    Item(gui, i);
                }
            }

            if (gui.Pass == Pass.Pass2Render)
            {
                FollowTail(gui);
            }
        }
    }

    void Item(Gui gui, int index)
    {
        var id = $"{PanelId}/entry/{index}";
        if (!drawn[index])
        {
            using (gui.Node(-1, blanks[index], id + "/blank").ExpandWidth().Enter())
            {
            }

            return;
        }

        var entry = entries[index];
        using (gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Spacing)).Enter())
        {
            Entry(gui, entry, id);
            if (gui.Pass == Pass.Pass2Render)
            {
                var record = measured.GetOrCreateValue(entry);
                var rect = gui.CurrentNode.Rect;
                (record.Stamp, record.Width, record.Height) = (StampOf(entry), logWidth, rect.H);
            }
        }
    }

    void FollowTail(Gui gui)
    {
        if (gui.GetScrollState(LogId) is not { } state)
        {
            return;
        }

        var max = state.MaxScroll.Y;
        var atBottom = max < 1f || MathF.Abs(state.ScrollOffset.Y - max) < 2f;
        if (!atBottom && state.ScrollOffset.Y < priorMax - 2f)
        {
            followTail = false;
        }
        else if (atBottom)
        {
            followTail = true;
        }

        if (followTail)
        {
            ScrollToEnd(gui, state);
        }

        priorMax = max;
    }

    static void ScrollToEnd(Gui gui, ScrollState state)
    {
        var before = state.ScrollOffset.Y;
        gui.ScrollToBottom(LogId);
        if (MathF.Abs(before - state.ScrollOffset.Y) > 0.5f)
        {
            gui.RequestFrame();
        }
    }

    void ToggleExpanded(Gui gui, ChatEntry entry)
    {
        if (!expanded.Remove(entry))
        {
            expanded.Add(entry);
        }

        // Unfolding must not jump to the end.
        followTail = false;
        gui.RequestFrame();
    }
}

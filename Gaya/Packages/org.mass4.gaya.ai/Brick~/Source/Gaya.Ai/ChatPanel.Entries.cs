using System.Runtime.CompilerServices;

namespace Gaya.Ai;

/// <summary>
/// How each kind of history entry is drawn. Everything an agent wrote is untrusted: nothing opens or loads by itself.
/// </summary>
public sealed partial class ChatPanel
{
    readonly ConditionalWeakTable<AnswerEntry, Tuple<string, IReadOnlyList<AnswerPart>>> parts = [];

    void Entry(Gui gui, ChatEntry entry, string id)
    {
        switch (entry)
        {
            case UserEntry user:
                UserMessage(gui, user, id);
                break;
            case AnswerEntry answer:
                Answer(gui, answer, id);
                break;
            case ThoughtEntry thought:
                Thought(gui, thought, id);
                break;
            case ToolEntry tool:
                Tool(gui, tool, id);
                break;
            case PlanEntry plan:
                Plan(gui, plan);
                break;
            case NoticeEntry notice:
                ChatUi.Note(gui, notice.Text, notice.IsError ? Theme.Error : Theme.InkDim);
                break;
            case TurnEntry turn:
                TurnEnd(gui, turn);
                break;
        }
    }

    void UserMessage(Gui gui, UserEntry user, string id)
    {
        using (gui.Node(-1, -1, id + "/user").ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Spacing)
                   .Padding(Theme.Padding).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Field, Theme.Radius + Theme.RadiusSmall);
            }

            if (user.Text.Length > 0)
            {
                ChatUi.Selectable(gui, user.Text);
            }

            if (user.Files.Count > 0)
            {
                using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Spacing).Enter())
                {
                    for (var i = 0; i < user.Files.Count; i++)
                    {
                        if (Chip(gui, ChatUi.NameOf(user.Files[i]), $"{id}/file{i}", user.Files[i]))
                        {
                            OpenLink(user.Files[i]);
                        }
                    }
                }
            }
        }
    }

    bool Chip(Gui gui, string label, string id, string tooltip, bool removable = false)
    {
        var pressed = false;
        var width = gui.MeasureTextWidth(label, ChatUi.SmallSize) + Theme.RowHeight + Theme.Gap;
        using (gui.Node(width, Theme.RowHeight, id).Direction(Axis.Horizontal).Gap(Theme.Spacing)
                   .Padding(Theme.Padding, 0).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Chrome, Theme.RadiusSmall);
            }

            pressed = ChatUi.Clicked(gui);
            ChatUi.Icon(gui, removable ? Icons.Close : Icons.Attach, Theme.InkDim, Theme.FontSizeSmall);
            gui.DrawText(label, ChatUi.SmallSize, Theme.Ink, centerInRect: false);
            gui.Tooltip(gui.CurrentNode, tooltip, maxWidth: Theme.DialogWidth, id: id + "/tip");
        }

        return pressed;
    }

    void Answer(Gui gui, AnswerEntry answer, string id)
    {
        if (!parts.TryGetValue(answer, out var cached) || !ReferenceEquals(cached.Item1, answer.Text))
        {
            cached = Tuple.Create(answer.Text, AnswerParts.Split(answer.Text, IsFile));
            parts.AddOrUpdate(answer, cached);
        }

        for (var i = 0; i < cached.Item2.Count; i++)
        {
            var part = cached.Item2[i];
            if (part.IsCode)
            {
                Code(gui, part, $"{id}/code{i}");
                continue;
            }

            Prose(gui, part.Text, $"{id}/text{i}");
        }

        CopyAnswer(gui, answer, id);
    }

    void Prose(Gui gui, string markdown, string id)
    {
        using (gui.Node(-1, -1, id).ExpandWidth().Enter())
        {
            gui.SetTextSize(ChatUi.BodySize);
            gui.SetTextColor(Theme.Ink);
            var result = gui.Markdown(markdown);
            if (gui.Pass == Pass.Pass2Render && result.ClickedLink is { } link)
            {
                OpenLink(link);
            }
        }
    }

    // Under the newest answer only, once it is complete.
    void CopyAnswer(Gui gui, AnswerEntry answer, string id)
    {
        if (entries.Count > 0 && LastAnswer() == answer && model.Current?.State is not ChatState.Working)
        {
            using (gui.Node(-1, Theme.RowHeight).ExpandWidth().Direction(Axis.Horizontal).Enter())
            {
                if (ChatUi.IconButton(gui, Icons.Copy, T(L("Copy answer")), id + "/copy"))
                {
                    gui.Input.SetClipboardText(answer.Text);
                }
            }
        }
    }

    ChatEntry? LastAnswer() => entries.LastOrDefault(static e => e is AnswerEntry);

    bool IsFile(string path) => ConsoleLinks.Find(path, model.Folder) is [{ Start: 0, IsUrl: false } link]
        && link.Length == path.Length && File.Exists(link.Target);

    void Code(Gui gui, AnswerPart part, string id)
    {
        using (gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Padding(Theme.Padding, Theme.Spacing)
                   .Gap(Theme.Spacing / 2f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Field, Theme.Radius);
            }

            using (gui.Node(-1, Theme.RowHeight).ExpandWidth().Direction(Axis.Horizontal).AlignContentY(0.5f)
                       .Enter())
            {
                using (gui.Node().ExpandWidth().Enter())
                {
                    gui.DrawText(part.Language, ChatUi.SmallSize, Theme.InkDim, centerInRect: false);
                }

                if (ChatUi.IconButton(gui, Icons.Copy, T(L("Copy code")), id + "/copy"))
                {
                    gui.Input.SetClipboardText(part.Text);
                }
            }

            ChatUi.Selectable(gui, part.Text, font: gui.Fonts.ResolveRole(FontRole.Code), size: ChatUi.SmallSize);
        }
    }

    // A line that folds: caret, icon, title and state.
    void Fold(Gui gui, ChatEntry entry, string id, string? icon, Color iconColor, string title, string state,
        Color stateColor)
    {
        using (gui.Node(-1, Theme.RowHeight, id + "/fold").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).AlignContentY(0.5f).Enter())
        {
            if (ChatUi.Clicked(gui))
            {
                ToggleExpanded(gui, entry);
            }

            ChatUi.Icon(gui, expanded.Contains(entry) ? Icons.CaretDown : Icons.CaretRight, Theme.InkDim, Theme.FontSizeTiny);
            if (icon is not null)
            {
                ChatUi.Icon(gui, icon, iconColor);
            }

            using (gui.Node().ExpandWidth().ExpandHeight().AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                gui.DrawText(title, ChatUi.SmallSize, Theme.Ink, centerInRect: false);
            }

            if (state.Length > 0)
            {
                gui.DrawText(state, ChatUi.SmallSize, stateColor, centerInRect: false);
            }
        }
    }

    void Thought(Gui gui, ThoughtEntry thought, string id)
    {
        Fold(gui, thought, id, null, Theme.InkDim, T(L("Thought")), string.Empty, Theme.InkDim);
        if (expanded.Contains(thought))
        {
            ChatUi.Selectable(gui, thought.Text, Theme.InkDim, size: ChatUi.SmallSize);
        }
    }

    void Plan(Gui gui, PlanEntry plan)
    {
        foreach (var step in plan.Steps)
        {
            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Gap).Enter())
            {
                var (icon, color) = step.Status switch
                {
                    PlanStatus.Done => (Icons.Check, Theme.Success),
                    PlanStatus.Active => (Icons.CaretRight, Theme.Info),
                    _ => (Icons.PlayPause, Theme.InkFaint),
                };
                using (gui.Node(Theme.Gap * 2f, Theme.RowHeight).AlignContentY(0.5f).Enter())
                {
                    ChatUi.Icon(gui, icon, color, Theme.FontSizeSmall);
                }

                using (gui.Node().ExpandWidth().Enter())
                {
                    ChatUi.Note(gui, step.Text, step.Status == PlanStatus.Done ? Theme.InkDim : Theme.Ink);
                }
            }
        }
    }

    void TurnEnd(Gui gui, TurnEntry turn)
    {
        if (turn.Outcome == TurnOutcome.Failed && turn.Error is { Length: > 0 } error)
        {
            ChatUi.Note(gui, error, Theme.Error);
        }

        if (model.Preferences.ShowTurnDetails)
        {
            ChatUi.Note(gui, ChatText.TurnSummary(turn, T), Theme.InkFaint);
        }
        else if (turn.Outcome == TurnOutcome.Interrupted)
        {
            ChatUi.Note(gui, T(L("Stopped")), Theme.InkFaint);
        }
    }
}

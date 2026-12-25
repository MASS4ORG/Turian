using System.Globalization;

namespace Gaya.Ai;

/// <summary>The message box with its attachments, the file completion and the pickers below it.</summary>
public sealed partial class ChatPanel
{
    const string ComposerId = PanelId + "/composer";
    const float NarrowWidth = 360f;

    readonly FileCompletion completion = new();
    bool modeOpen;
    bool narrow;
    bool narrowNext;
    int focusTries;
    float barWidth;
    float chooserWidth;

    void ComposerArea(Gui gui)
    {
        var draft = model.Draft;
        using (gui.Node(-1, -1, PanelId + "/input").ExpandWidth().Direction(Axis.Vertical)
                   .Gap(Theme.Scale(Theme.Spacing)).Enter())
        {
            Attachments(gui, draft);
            Suggestions(gui, draft);
            var text = draft.Text;
            var grab = model.FocusComposer;
            var result = Composer.Draw(gui, ComposerId, ref text, new(
                string.Format(CultureInfo.CurrentCulture, T(L("Message the agent, {0} sends")), SendKeyName),
                grab, model.Preferences.SendWith == SendKey.Enter, model.Preferences.FormatMessage, CompletionKeys));
            draft.Text = text;
            if (gui.Pass == Pass.Pass2Render)
            {
                KeepFocusRequest(gui);
                if (result.Submit)
                {
                    model.Send();
                    followTail = true;
                    gui.RequestFrame();
                }
                else if (result.Recall)
                {
                    model.Recall();
                    gui.RequestFrame();
                }

                completion.Update(gui, model, draft.Text);
            }

            Pickers(gui);
        }
    }

    string SendKeyName => model.Preferences.SendWith == SendKey.Enter ? "Enter"
        : OperatingSystem.IsMacOS() ? "Cmd+Enter" : "Ctrl+Enter";

    void Attachments(Gui gui, ChatDraft draft)
    {
        if (draft.Files.Count == 0)
        {
            return;
        }

        using (gui.Node(-1, -1, PanelId + "/attachments").ExpandWidth().Direction(Axis.Vertical)
                   .Gap(Theme.Scale(2f)).Enter())
        {
            for (var i = 0; i < draft.Files.Count; i++)
            {
                var path = draft.Files[i];
                if (Chip(gui, ChatUi.NameOf(path), $"{PanelId}/attachment/{i}", path, removable: true))
                {
                    draft.Files.RemoveAt(i);
                    gui.RequestFrame();
                    break;
                }
            }
        }
    }

    bool CompletionKeys(Gui gui, TextEditState state) => completion.Keys(gui, state, model);

    void Suggestions(Gui gui, ChatDraft draft)
    {
        var found = completion.Matches;
        if (found.Count == 0)
        {
            return;
        }

        using (gui.Node(-1, -1, PanelId + "/suggestions").ExpandWidth().Direction(Axis.Vertical)
                   .Padding(Theme.Scale(2f)).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Popup, Theme.Scale(Theme.Radius));
            }

            for (var i = 0; i < found.Count; i++)
            {
                using (gui.Node(-1, Theme.Scale(20f), $"{PanelId}/suggestion/{i}").ExpandWidth()
                           .Padding(Theme.Scale(6f), 0).AlignContentY(0.5f).Enter())
                {
                    if (i == completion.Selected && gui.Pass == Pass.Pass2Render)
                    {
                        gui.DrawBackgroundRect(Theme.AccentFill, Theme.Scale(Theme.RadiusSmall));
                    }

                    gui.ClipContent();
                    gui.DrawText(Relative(found[i]), ChatUi.SmallSize, Theme.Ink, centerInRect: false);
                    if (ChatUi.Clicked(gui))
                    {
                        draft.Text = completion.Accept(model, draft.Text, i);
                        model.FocusComposer = true;
                        gui.RequestFrame();
                    }
                }
            }
        }
    }

    // A closing popup or menu hands the keyboard back to its button at the end of that frame, so the request stays
    // until the box has the keyboard; the limit keeps a dialog on top from being asked forever.
    void KeepFocusRequest(Gui gui)
    {
        if (model.FocusComposer && !gui.HasFocus(ComposerId + "/text") && ++focusTries <= 3)
        {
            gui.RequestFrame();
            return;
        }

        model.FocusComposer = false;
        focusTries = 0;
    }

    // A narrow dock gives the model a row of its own and cuts the labels that do not fit.
    void Pickers(Gui gui)
    {
        using (gui.Node(-1, -1, PanelId + "/pickers").ExpandWidth().Direction(Axis.Vertical)
                   .Gap(Theme.Scale(4f)).Enter())
        {
            if (narrow)
            {
                picker.Button(gui, barWidth);
            }

            using (gui.Node(-1, Theme.Scale(26f), PanelId + "/bar").ExpandWidth().Direction(Axis.Horizontal)
                       .Gap(Theme.Scale(Theme.Spacing)).AlignContentY(0.5f).Enter())
            {
                if (ChatUi.IconButton(gui, Icons.Attach, T(L("Attach file")), PanelId + "/attach"))
                {
                    model.BrowseForFile();
                }

                using (gui.Node(-1, -1, PanelId + "/choosers").ExpandWidth().ExpandHeight()
                           .Direction(Axis.Horizontal).Gap(Theme.Scale(Theme.Spacing)).AlignContentY(0.5f).Enter())
                {
                    gui.ClipContent();
                    if (!narrow)
                    {
                        picker.Button(gui, chooserWidth > 0 ? chooserWidth - ModeWidth(gui) : null);
                    }

                    Mode(gui);
                    Measure(gui, ref chooserWidth);
                }

                SendButton(gui);
            }

            Measure(gui, ref barWidth);
            if (gui.Pass == Pass.Pass2Render && barWidth < Theme.Scale(NarrowWidth) != narrowNext)
            {
                narrowNext = !narrowNext;
                gui.RequestFrame();
            }
        }

        picker.Popup(gui);
    }

    // What this frame laid out sizes the labels of the next.
    static void Measure(Gui gui, ref float width)
    {
        if (gui.Pass == Pass.Pass2Render && Math.Abs(gui.CurrentNode.Rect.W - width) > 0.5f)
        {
            width = gui.CurrentNode.Rect.W;
            gui.RequestFrame();
        }
    }

    // What the mode takes of the row it shares with the model.
    float ModeWidth(Gui gui) => model.Mode is { } mode
        ? gui.MeasureTextWidth(mode.Name) + ChatUi.ButtonPadding + Theme.Scale(20f + Theme.Spacing)
        : 0;

    // What the agent may do without asking, such as planning only or editing freely.
    void Mode(Gui gui)
    {
        if (model.Agent?.Catalog is null || model.Mode is not { } current)
        {
            return;
        }

        var tip = T(L("What the agent may do without asking you."));
        if (ChatUi.FittedButton(gui, current.Name, PanelId + "/mode", narrow && chooserWidth > 0 ? chooserWidth : null,
                Icons.Lock, current.Description is { } description ? $"{tip}\n{description}" : tip))
        {
            modeOpen = true;
        }

        var was = modeOpen;
        gui.ContextMenu(ref modeOpen, menu =>
        {
            foreach (var mode in model.Agent?.Catalog?.Modes ?? [])
            {
                menu.Item(mode.Name, () => model.SetMode(mode.Id), tooltip: mode.Description);
            }
        }, id: PanelId + "/modeMenu");
        Closed(gui, was, modeOpen);
    }

    // After a choice or a cancel the user just types on.
    void Closed(Gui gui, bool was, bool open)
    {
        if (was && !open)
        {
            model.FocusComposer = true;
            gui.RequestFrame();
        }
    }

    void StopButton(Gui gui)
    {
        if (ChatUi.IconButton(gui, Icons.PlayStop, T(L("Stop")), PanelId + "/stop", color: Theme.Error))
        {
            model.Stop();
            gui.RequestFrame();
        }
    }

    void SendButton(Gui gui)
    {
        var working = model.Current?.State is ChatState.Working or ChatState.NeedsApproval;
        var draft = model.Draft;
        var ready = draft.Text.Trim().Length > 0 || draft.Files.Count > 0;
        if (working)
        {
            StopButton(gui);
        }

        if (!working || ready)
        {
            Submit(gui, $"{(working ? T(L("Queue")) : T(L("Send")))} ({SendKeyName})", ready);
        }
    }

    void Submit(Gui gui, string tooltip, bool ready)
    {
        if (ChatUi.IconButton(gui, Icons.Send, tooltip, PanelId + "/send", ready && model.ProviderId is not null))
        {
            model.Send();
            followTail = true;
            gui.RequestFrame();
        }
    }
}
